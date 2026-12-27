import React, { useState, useEffect, useRef, useCallback } from 'react';
import * as signalR from '@microsoft/signalr';
import {
  Flame, Snowflake, Beer, Pizza, Clock,
  Volume2, ChefHat, Bell, Wifi, ArrowRight, RefreshCw
} from 'lucide-react';
import { playNewOrderChime } from './audio';

export type ItemStation = 'KitchenHot' | 'KitchenCold' | 'Bar' | 'Pizza';
export type Station = ItemStation | 'All';
export type CardStatus = 'New' | 'InCooking' | 'Ready' | 'Served';

export interface KdsItem {
  id: string;
  name: string;
  quantity: number;
  station: ItemStation;
  modifiers?: string[];
  note?: string;
  status: 'Pending' | 'Done';
}

export interface KdsOrder {
  id: string;
  tableNumber: number;
  waiter: string;
  status: CardStatus;
  createdAt: number; // timestamp ms
  items: KdsItem[];
}

interface OrderSummaryDto {
  orderId: string;
  tableNumber: number;
  waiterId: string;
  status: 'Created' | 'InCooking' | 'Ready' | 'Served' | 'Paid' | 'Cancelled';
  visibleItems: Array<{
    tag: string;
    value: {
      dishId: string;
      dishName: string;
      quantity: number;
      unitPrice: number;
      station?: string;
      note?: string;
      modifiers?: string[];
    };
  }>;
  createdAt: string;
}

function mapStatusToCard(status: OrderSummaryDto['status']): CardStatus | null {
  switch (status) {
    case 'Created':
      return 'New';
    case 'InCooking':
      return 'InCooking';
    case 'Ready':
      return 'Ready';
    default:
      return null; // Served, Paid, Cancelled are no longer active on KDS
  }
}

function mapDtoToKdsOrder(dto: OrderSummaryDto, existing?: KdsOrder): KdsOrder | null {
  const cardStatus = mapStatusToCard(dto.status);
  if (!cardStatus || !dto.visibleItems || dto.visibleItems.length === 0) {
    return null;
  }

  return {
    id: dto.orderId,
    tableNumber: dto.tableNumber,
    waiter: dto.waiterId || 'Офіціант',
    status: cardStatus,
    createdAt: Date.parse(dto.createdAt) || Date.now(),
    items: dto.visibleItems.map((vi, idx) => {
      const itemId = vi.tag || `sig-${idx}`;
      const prevItem = existing?.items.find((i) => i.id === itemId);
      return {
        id: itemId,
        name: vi.value.dishName,
        quantity: vi.value.quantity,
        station: (vi.value.station as ItemStation) || 'KitchenHot',
        modifiers: vi.value.modifiers,
        note: vi.value.note,
        status: prevItem ? prevItem.status : 'Pending'
      };
    })
  };
}

export function App() {
  const [selectedStation, setSelectedStation] = useState<Station>('All');
  const [currentTime, setCurrentTime] = useState<number>(Date.now());
  const [isConnected, setIsConnected] = useState<boolean>(false);
  const [soundEnabled, setSoundEnabled] = useState<boolean>(true);
  const [orders, setOrders] = useState<KdsOrder[]>([]);

  const soundEnabledRef = useRef<boolean>(soundEnabled);
  useEffect(() => {
    soundEnabledRef.current = soundEnabled;
  }, [soundEnabled]);

  const fetchActiveOrders = useCallback(async () => {
    try {
      const res = await fetch('/api/orders');
      if (!res.ok) return;
      const dtos: OrderSummaryDto[] = await res.json();
      setOrders((prev) => {
        const next: KdsOrder[] = [];
        for (const dto of dtos) {
          const existing = prev.find((o) => o.id === dto.orderId);
          const mapped = mapDtoToKdsOrder(dto, existing);
          if (mapped) next.push(mapped);
        }
        return next;
      });
    } catch (err) {
      console.warn('Could not load initial KDS orders:', err);
    }
  }, []);

  // Update clock every second for elapsed timer
  useEffect(() => {
    const timer = setInterval(() => setCurrentTime(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);

  // Initial load + persistent SignalR Hub connection
  useEffect(() => {
    let cancelled = false;
    let retryTimer: ReturnType<typeof setTimeout> | null = null;

    const hubConnection = new signalR.HubConnectionBuilder()
      .withUrl('/hubs/orders')
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    hubConnection.on('OrderCreated', (dto: OrderSummaryDto) => {
      if (cancelled) return;
      const mapped = mapDtoToKdsOrder(dto);
      if (!mapped) return;
      if (soundEnabledRef.current) playNewOrderChime();
      setOrders((prev) => {
        const exists = prev.some((o) => o.id === mapped.id);
        return exists ? prev.map((o) => (o.id === mapped.id ? mapped : o)) : [mapped, ...prev];
      });
    });

    hubConnection.on('OrderUpdated', (dto: OrderSummaryDto) => {
      if (cancelled) return;
      setOrders((prev) => {
        const existing = prev.find((o) => o.id === dto.orderId);
        const mapped = mapDtoToKdsOrder(dto, existing);
        if (!mapped) {
          return prev.filter((o) => o.id !== dto.orderId);
        }
        if (!existing) {
          if (soundEnabledRef.current) playNewOrderChime();
          return [mapped, ...prev];
        }
        return prev.map((o) => (o.id === mapped.id ? mapped : o));
      });
    });

    hubConnection.onreconnected(() => {
      if (!cancelled) {
        setIsConnected(true);
        fetchActiveOrders();
      }
    });

    hubConnection.onclose(() => {
      if (!cancelled) setIsConnected(false);
    });

    const connectWithRetry = async () => {
      if (cancelled) return;
      await fetchActiveOrders();
      if (cancelled) return;
      try {
        if (hubConnection.state === signalR.HubConnectionState.Disconnected) {
          await hubConnection.start();
        }
        if (!cancelled) {
          setIsConnected(true);
          console.log('SignalR connected to OrderHub');
        }
      } catch {
        if (!cancelled) {
          setIsConnected(false);
          retryTimer = setTimeout(connectWithRetry, 2500);
        }
      }
    };

    connectWithRetry();

    return () => {
      cancelled = true;
      if (retryTimer) clearTimeout(retryTimer);
      hubConnection.stop();
    };
  }, [fetchActiveOrders]);

  // Create real test order on backend so Waiter & POS also see it
  const handleSimulateIncomingOrder = async () => {
    try {
      const response = await fetch('/api/orders', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          tableNumber: Math.floor(1 + Math.random() * 12),
          waiterId: 'Олександр К. (Тест)',
          clientId: 'kds-test-btn',
          initialItems: [
            {
              dishId: '00000000-0000-0000-0000-000000000101',
              dishName: 'Крафтовий Бургер з Яловичиною',
              quantity: 2,
              unitPrice: 240,
              station: 'KitchenHot'
            },
            {
              dishId: '00000000-0000-0000-0000-000000000301',
              dishName: 'Салат Цезар з Куркою гриль',
              quantity: 1,
              unitPrice: 195,
              station: 'KitchenCold'
            },
            {
              dishId: '00000000-0000-0000-0000-000000000502',
              dishName: 'Коктейль Aperol Spritz',
              quantity: 2,
              unitPrice: 185,
              station: 'Bar'
            }
          ]
        })
      });
      if (!response.ok) {
        throw new Error(`HTTP ${response.status}`);
      }
    } catch (err) {
      console.warn('Test order API call failed:', err);
    }
  };

  // Progress status: New -> InCooking -> Ready -> Served (persisted in OrderService!)
  const handleAdvanceStatus = async (orderId: string) => {
    const order = orders.find((o) => o.id === orderId);
    if (!order) return;

    let nextServerStatus: 'InCooking' | 'Ready' | 'Served' = 'InCooking';
    let nextCardStatus: CardStatus = 'InCooking';

    if (order.status === 'New') {
      nextServerStatus = 'InCooking';
      nextCardStatus = 'InCooking';
    } else if (order.status === 'InCooking') {
      nextServerStatus = 'Ready';
      nextCardStatus = 'Ready';
    } else if (order.status === 'Ready') {
      nextServerStatus = 'Served';
      nextCardStatus = 'Served';
    }

    // Optimistic UI update
    setOrders((prev) =>
      prev
        .map((o) => (o.id === orderId ? { ...o, status: nextCardStatus } : o))
        .filter((o) => o.status !== 'Served')
    );

    try {
      const response = await fetch(`/api/orders/${orderId}/status`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          newStatus: nextServerStatus,
          changedBy: 'Кухар KDS'
        })
      });
      if (!response.ok) {
        await fetchActiveOrders();
      }
    } catch (err) {
      console.error('Failed to update order status:', err);
      await fetchActiveOrders();
    }
  };

  // Toggle individual item done checkbox
  const handleToggleItemDone = (orderId: string, itemId: string) => {
    setOrders((prev) =>
      prev.map((o) => {
        if (o.id !== orderId) return o;
        return {
          ...o,
          items: o.items.map((i) => (i.id === itemId ? { ...i, status: i.status === 'Done' ? 'Pending' : 'Done' } : i))
        };
      })
    );
  };

  // Filter orders by station
  const filteredOrders = orders.filter((o) => {
    if (selectedStation === 'All') return true;
    return o.items.some((i) => i.station === selectedStation);
  });

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100vh', backgroundColor: 'transparent' }}>
      {/* Top KDS Header */}
      <header style={{
        display: 'flex', alignItems: 'center', justifyContent: 'space-between',
        padding: '12px 24px', backgroundColor: 'rgba(17, 24, 39, 0.88)',
        backdropFilter: 'blur(12px)', borderBottom: '1px solid rgba(75, 85, 99, 0.35)',
        boxShadow: '0 4px 20px rgba(0, 0, 0, 0.35)'
      }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: '12px' }}>
          <ChefHat size={28} color="#f59e0b" />
          <h1 style={{ fontSize: '20px', fontWeight: 'bold', margin: 0, color: '#f9fafb' }}>
            Кухонний Монітор KDS (Кухарський Екран)
          </h1>
          <span style={{
            fontSize: '12px', fontWeight: 'bold', padding: '4px 10px', borderRadius: '4px',
            backgroundColor: isConnected ? '#065f46' : '#78350f',
            color: isConnected ? '#6ee7b7' : '#fde68a',
            display: 'flex', alignItems: 'center', gap: '4px'
          }}>
            <Wifi size={13} /> {isConnected ? 'SignalR Живий (<50ms)' : 'Перепідключення...'}
          </span>
        </div>

        {/* Station Selectors */}
        <div style={{ display: 'flex', gap: '8px' }}>
          {(['All', 'KitchenHot', 'KitchenCold', 'Pizza', 'Bar'] as Station[]).map((station) => {
            const isSelected = selectedStation === station;
            let icon = <ChefHat size={16} />;
            let label = 'Усі цехи';

            if (station === 'KitchenHot') { icon = <Flame size={16} />; label = 'Гарячий цех'; }
            if (station === 'KitchenCold') { icon = <Snowflake size={16} />; label = 'Холодний цех'; }
            if (station === 'Pizza') { icon = <Pizza size={16} />; label = 'Піца'; }
            if (station === 'Bar') { icon = <Beer size={16} />; label = 'Бар'; }

            return (
              <button
                key={station}
                onClick={() => setSelectedStation(station)}
                style={{
                  display: 'flex', alignItems: 'center', gap: '6px',
                  padding: '8px 14px', borderRadius: '8px', fontSize: '13px', fontWeight: 'bold',
                  border: isSelected ? '2px solid #f59e0b' : '1px solid #374151',
                  backgroundColor: isSelected ? '#1e293b' : '#0f172a',
                  color: isSelected ? '#f59e0b' : '#9ca3af',
                  cursor: 'pointer'
                }}
              >
                {icon}
                {label}
              </button>
            );
          })}
        </div>

        {/* Right Controls */}
        <div style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
          <button
            onClick={() => fetchActiveOrders()}
            style={{
              padding: '8px', borderRadius: '8px', border: '1px solid #374151',
              backgroundColor: '#1e293b', color: '#e2e8f0', cursor: 'pointer'
            }}
            title="Оновити чергу з сервера"
          >
            <RefreshCw size={18} />
          </button>
          <button
            onClick={() => setSoundEnabled((prev) => !prev)}
            style={{
              padding: '8px', borderRadius: '8px', border: '1px solid #374151',
              backgroundColor: soundEnabled ? '#0284c7' : '#374151', color: '#fff', cursor: 'pointer'
            }}
            title={soundEnabled ? 'Звук увімкнено' : 'Звук вимкнено'}
          >
            <Volume2 size={18} />
          </button>
          <button
            onClick={handleSimulateIncomingOrder}
            style={{
              display: 'flex', alignItems: 'center', gap: '6px',
              padding: '8px 14px', borderRadius: '8px', border: 'none',
              backgroundColor: '#10b981', color: '#fff', fontSize: '13px', fontWeight: 'bold', cursor: 'pointer'
            }}
          >
            <Bell size={16} /> + Тест Замовлення
          </button>
        </div>
      </header>

      {/* Orders Kanban Grid */}
      <main style={{
        flex: 1, padding: '20px', overflowX: 'auto', overflowY: 'hidden',
        display: 'flex', gap: '18px'
      }}>
        {filteredOrders.length === 0 ? (
          <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', width: '100%', color: '#6b7280', fontSize: '18px' }}>
            Черга порожня! Очікування нових замовлень від офіціантів...
          </div>
        ) : (
          filteredOrders.map((order) => {
            const elapsedSeconds = Math.max(0, Math.floor((currentTime - order.createdAt) / 1000));
            const minutes = Math.floor(elapsedSeconds / 60);
            const seconds = elapsedSeconds % 60;
            const timeString = `${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`;

            // SLA Color Coding
            let slaColor = '#10b981'; // Green (< 10 mins)
            let isOverdue = false;
            if (minutes >= 10 && minutes < 20) {
              slaColor = '#f59e0b'; // Orange warning (10-20 mins)
            } else if (minutes >= 20) {
              slaColor = '#ef4444'; // Red overdue (> 20 mins)
              isOverdue = true;
            }

            // Card status colors
            let headerBg = '#1e3a8a'; // New: Blue
            let statusBadge = 'НОВЕ';
            let nextAction = 'ПОЧАТИ ГОТУВАННЯ';
            let nextBtnBg = '#eab308';
            let nextBtnColor = '#000';

            if (order.status === 'InCooking') {
              headerBg = '#854d0e'; // InCooking: Yellow/Brown
              statusBadge = 'ГОТУЄТЬСЯ';
              nextAction = 'ВІДМІТИТИ ГОТОВИМ';
              nextBtnBg = '#10b981';
              nextBtnColor = '#fff';
            } else if (order.status === 'Ready') {
              headerBg = '#065f46'; // Ready: Green
              statusBadge = 'ГОТОВО ДО ВИДАЧІ';
              nextAction = 'ВИДАНО ОФІЦІАНТУ';
              nextBtnBg = '#3b82f6';
              nextBtnColor = '#fff';
            }

            const visibleItems = selectedStation === 'All'
              ? order.items
              : order.items.filter((i) => i.station === selectedStation);

            return (
              <div
                key={order.id}
                style={{
                  width: '320px', minWidth: '320px', height: '100%',
                  backgroundColor: '#111827', borderRadius: '12px',
                  border: `2px solid ${slaColor}`,
                  display: 'flex', flexDirection: 'column',
                  overflow: 'hidden', boxShadow: '0 10px 15px -3px rgba(0, 0, 0, 0.5)'
                }}
              >
                {/* Order Header */}
                <div style={{
                  padding: '12px 16px', backgroundColor: headerBg,
                  display: 'flex', justifyContent: 'space-between', alignItems: 'center'
                }}>
                  <div>
                    <span style={{ fontSize: '20px', fontWeight: '900', color: '#fff' }}>
                      Стіл #{order.tableNumber}
                    </span>
                    <div style={{ fontSize: '11px', color: '#e2e8f0', marginTop: '2px' }}>
                      #{order.id.slice(0, 8)} | {order.waiter}
                    </div>
                  </div>

                  {/* Timer & SLA */}
                  <div style={{
                    display: 'flex', alignItems: 'center', gap: '4px',
                    padding: '4px 8px', borderRadius: '6px', backgroundColor: '#0f172a',
                    color: slaColor, fontWeight: 'bold', fontSize: '14px',
                    border: `1px solid ${slaColor}`
                  }} className={isOverdue ? 'animate-pulse-fast' : ''}>
                    <Clock size={15} />
                    {timeString}
                  </div>
                </div>

                {/* Status Sub-bar */}
                <div style={{
                  padding: '6px 16px', backgroundColor: '#1f2937',
                  display: 'flex', justifyContent: 'space-between', fontSize: '12px', fontWeight: 'bold'
                }}>
                  <span style={{ color: '#9ca3af' }}>Статус:</span>
                  <span style={{ color: '#fff' }}>{statusBadge}</span>
                </div>

                {/* Items List */}
                <div style={{ flex: 1, padding: '14px', overflowY: 'auto', display: 'flex', flexDirection: 'column', gap: '10px' }}>
                  {visibleItems.map((item) => {
                    const isDone = item.status === 'Done';
                    return (
                      <div
                        key={item.id}
                        onClick={() => handleToggleItemDone(order.id, item.id)}
                        style={{
                          padding: '10px', borderRadius: '8px',
                          backgroundColor: isDone ? '#064e3b' : '#1f2937',
                          border: isDone ? '1px solid #10b981' : '1px solid #374151',
                          cursor: 'pointer', opacity: isDone ? 0.65 : 1
                        }}
                      >
                        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start' }}>
                          <span style={{
                            fontSize: '15px', fontWeight: 'bold',
                            textDecoration: isDone ? 'line-through' : 'none',
                            color: isDone ? '#a7f3d0' : '#fff'
                          }}>
                            {item.quantity} × {item.name}
                          </span>
                          <span style={{
                            fontSize: '11px', padding: '2px 6px', borderRadius: '4px',
                            backgroundColor: '#374151', color: '#93c5fd'
                          }}>
                            {item.station}
                          </span>
                        </div>

                        {item.modifiers && item.modifiers.length > 0 && (
                          <div style={{ fontSize: '12px', color: '#fde047', marginTop: '4px' }}>
                            ⚡ {item.modifiers.join(', ')}
                          </div>
                        )}

                        {item.note && (
                          <div style={{ fontSize: '12px', color: '#f87171', marginTop: '4px', fontWeight: 'bold' }}>
                            ⚠ {item.note}
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>

                {/* Bottom Card Action (Advance Status) */}
                <div style={{ padding: '12px', backgroundColor: '#111827', borderTop: '1px solid #1f2937' }}>
                  <button
                    onClick={() => handleAdvanceStatus(order.id)}
                    style={{
                      width: '100%', padding: '14px', borderRadius: '8px', border: 'none',
                      backgroundColor: nextBtnBg, color: nextBtnColor,
                      fontSize: '15px', fontWeight: '900', cursor: 'pointer',
                      display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '8px'
                    }}
                  >
                    {nextAction}
                    <ArrowRight size={18} />
                  </button>
                </div>
              </div>
            );
          })
        )}
      </main>
    </div>
  );
}
