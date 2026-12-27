import React, { useState, useEffect, useRef, useCallback } from 'react';
import * as signalR from '@microsoft/signalr';
import {
  CreditCard, Banknote, Gift, Split,
  AlertTriangle, Receipt, ShieldCheck, FileText, RefreshCw, Wifi
} from 'lucide-react';

type BackendOrderStatus = 'Created' | 'InCooking' | 'Ready' | 'Served' | 'Paid' | 'Cancelled';

interface OrderItem {
  id: string;
  dishId: string;
  name: string;
  price: number;
  quantity: number;
  guestNumber: number; // For split check
}

interface Order {
  id: string;
  tableNumber: number;
  waiter: string;
  status: BackendOrderStatus;
  paidAmount: number;
  totalAmount: number;
  createdAt: string;
  items: OrderItem[];
}

interface OrderSummaryDto {
  orderId: string;
  tableNumber: number;
  waiterId: string;
  status: BackendOrderStatus;
  totalAmount: number;
  paidAmount: number;
  visibleItems: Array<{
    tag: string;
    value: {
      dishId: string;
      dishName: string;
      quantity: number;
      unitPrice: number;
    };
  }>;
  createdAt: string;
}

interface FiscalReceipt {
  fiscalNumber: string;
  sum: number;
  vat: number;
  date: string;
  mac: string;
  verificationUrl: string;
  paymentMethod: string;
  cashier: string;
}

const STATUS_BADGE: Record<BackendOrderStatus, { label: string; bg: string; color: string }> = {
  Created: { label: 'На кухні', bg: '#1e3a8a', color: '#93c5fd' },
  InCooking: { label: 'Готується', bg: '#78350f', color: '#fde68a' },
  Ready: { label: 'Готово до видачі', bg: '#065f46', color: '#6ee7b7' },
  Served: { label: 'Видано • До оплати', bg: '#15803d', color: '#dcfce7' },
  Paid: { label: 'Оплачено', bg: '#334155', color: '#cbd5e1' },
  Cancelled: { label: 'Скасовано', bg: '#7f1d1d', color: '#fecaca' }
};

function mapDtoToPosOrder(dto: OrderSummaryDto, existing?: Order): Order {
  const timeStr = new Date(dto.createdAt).toLocaleTimeString('uk-UA', { hour: '2-digit', minute: '2-digit' });
  return {
    id: dto.orderId,
    tableNumber: dto.tableNumber,
    waiter: dto.waiterId || 'Офіціант',
    status: dto.status,
    paidAmount: dto.paidAmount,
    totalAmount: dto.totalAmount,
    createdAt: timeStr,
    items: (dto.visibleItems || []).map((vi) => {
      const prev = existing?.items.find((i) => i.id === vi.tag);
      return {
        id: vi.tag,
        dishId: vi.value.dishId,
        name: vi.value.dishName,
        price: vi.value.unitPrice,
        quantity: vi.value.quantity,
        guestNumber: prev?.guestNumber ?? 1
      };
    })
  };
}

export function App() {
  const [orders, setOrders] = useState<Order[]>([]);
  const [selectedOrder, setSelectedOrder] = useState<Order | null>(null);
  const [statusFilter, setStatusFilter] = useState<'all' | 'ready'>('all');
  const [isConnected, setIsConnected] = useState<boolean>(false);

  const [splitMode, setSplitMode] = useState<boolean>(false);
  const [activeGuest, setActiveGuest] = useState<number>(1);
  const [paymentMethod, setPaymentMethod] = useState<'Card' | 'Cash' | 'Certificate'>('Card');
  const [cashTendered, setCashTendered] = useState<number>(0);
  const [isProcessing, setIsProcessing] = useState<boolean>(false);
  const [issuedReceipt, setIssuedReceipt] = useState<FiscalReceipt | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  // Track partially paid guests in split mode within session
  const [paidGuestKeys, setPaidGuestKeys] = useState<Record<string, number[]>>({});

  // Shift & Cash Box Management
  const [cashInDrawer, setCashInDrawer] = useState<number>(3500);
  const [shiftZReport, setShiftZReport] = useState<string | null>(null);
  const [isPrroSimulatedError, setIsPrroSimulatedError] = useState<boolean>(false);

  const togglePrroSimulation = async () => {
    const nextState = !isPrroSimulatedError;
    try {
      await fetch('/api/fiscal/configure-simulator', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ simulateFailure: nextState, failureRatePercent: nextState ? 100 : 0 })
      });
      setIsPrroSimulatedError(nextState);
    } catch (e) {
      console.error('Failed to configure simulator:', e);
    }
  };

  const selectedOrderIdRef = useRef<string | null>(null);
  useEffect(() => {
    selectedOrderIdRef.current = selectedOrder?.id ?? null;
  }, [selectedOrder]);

  const fetchOpenOrders = useCallback(async () => {
    try {
      const res = await fetch('/api/orders');
      if (!res.ok) return;
      const dtos: OrderSummaryDto[] = await res.json();
      setOrders((prev) => {
        const mapped = dtos
          .filter((d) => d.status !== 'Paid' && d.status !== 'Cancelled' && (d.visibleItems?.length ?? 0) > 0)
          .map((d) => mapDtoToPosOrder(d, prev.find((o) => o.id === d.orderId)));

        // Sync currently selected order if still active
        if (selectedOrderIdRef.current) {
          const refreshedSel = mapped.find((m) => m.id === selectedOrderIdRef.current) ?? null;
          setSelectedOrder(refreshedSel);
        } else if (mapped.length > 0 && !selectedOrderIdRef.current) {
          setSelectedOrder(mapped[0]);
        }
        return mapped;
      });
    } catch (err) {
      console.warn('Could not fetch active POS orders:', err);
    }
  }, []);

  // Connect SignalR Hub for real-time updates from Waiter & KDS
  useEffect(() => {
    let cancelled = false;
    let retryTimer: ReturnType<typeof setTimeout> | null = null;

    const hubConnection = new signalR.HubConnectionBuilder()
      .withUrl('/hubs/orders')
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    const handleServerEvent = (dto: OrderSummaryDto) => {
      if (cancelled) return;

      if (dto.status === 'Paid' || dto.status === 'Cancelled' || !dto.visibleItems || dto.visibleItems.length === 0) {
        setOrders((prev) => prev.filter((o) => o.id !== dto.orderId));
        if (selectedOrderIdRef.current === dto.orderId) {
          setSelectedOrder(null);
        }
        return;
      }

      setOrders((prev) => {
        const existing = prev.find((o) => o.id === dto.orderId);
        const mapped = mapDtoToPosOrder(dto, existing);
        if (selectedOrderIdRef.current === dto.orderId) {
          setSelectedOrder(mapped);
        }
        return existing ? prev.map((o) => (o.id === mapped.id ? mapped : o)) : [mapped, ...prev];
      });
    };

    hubConnection.on('OrderCreated', handleServerEvent);
    hubConnection.on('OrderUpdated', handleServerEvent);

    hubConnection.onreconnected(() => {
      if (!cancelled) {
        setIsConnected(true);
        fetchOpenOrders();
      }
    });

    hubConnection.onclose(() => {
      if (!cancelled) setIsConnected(false);
    });

    const connectWithRetry = async () => {
      if (cancelled) return;
      await fetchOpenOrders();
      if (cancelled) return;
      try {
        if (hubConnection.state === signalR.HubConnectionState.Disconnected) {
          await hubConnection.start();
        }
        if (!cancelled) setIsConnected(true);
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
  }, [fetchOpenOrders]);

  const paidGuestsForSelected = selectedOrder ? paidGuestKeys[selectedOrder.id] || [] : [];

  // Filter items for current split guest or remaining unpaid items
  const displayedItems = selectedOrder
    ? splitMode
      ? selectedOrder.items.filter((i) => i.guestNumber === activeGuest)
      : selectedOrder.items.filter((i) => !paidGuestsForSelected.includes(i.guestNumber))
    : [];

  const itemsTotal = displayedItems.reduce((acc, i) => acc + i.price * i.quantity, 0);
  const currentTotal =
    !splitMode && selectedOrder && selectedOrder.paidAmount > 0
      ? Math.max(0, selectedOrder.totalAmount - selectedOrder.paidAmount)
      : itemsTotal;

  const currentVat = Math.round((currentTotal * 0.20 / 1.20) * 100) / 100;
  const changeDue = Math.max(0, cashTendered - currentTotal);

  // Move item between guests during split check
  const handleAssignGuest = (itemId: string, newGuest: number) => {
    if (!selectedOrder) return;
    const updated = {
      ...selectedOrder,
      items: selectedOrder.items.map((i) => (i.id === itemId ? { ...i, guestNumber: newGuest } : i))
    };
    setSelectedOrder(updated);
    setOrders((prev) => prev.map((o) => (o.id === updated.id ? updated : o)));
  };

  // Execute Checkout Saga
  const handlePayAndFiscalize = async () => {
    if (!selectedOrder || currentTotal <= 0) return;
    setIsProcessing(true);
    setErrorMessage(null);

    try {
      const response = await fetch('/api/fiscal/checkout', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          sagaId: crypto.randomUUID(),
          orderId: selectedOrder.id,
          amount: currentTotal,
          paymentMethod,
          cashierId: 'cashier-main-01',
          items: displayedItems.map((i) => ({
            dishId: i.dishId,
            name: i.name,
            quantity: i.quantity,
            unitPrice: i.price,
            vatRate: 0.20
          }))
        })
      });

      const data = await response.json();

      if (response.ok && data.status === 'Completed') {
        const txId = data.paymentTransactionId || `TX-${Date.now()}`;

        // Immediately sync payment to OrderService (idempotent with NATS consumer)
        await fetch(`/api/orders/${selectedOrder.id}/pay`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            amount: currentTotal,
            paymentMethod,
            transactionId: txId
          })
        });

        const receipt: FiscalReceipt = {
          fiscalNumber: data.fiscalReceiptNumber,
          sum: currentTotal,
          vat: currentVat,
          date: new Date().toLocaleString('uk-UA'),
          mac: txId,
          verificationUrl: data.fiscalCheckUrl || `https://cabinet.tax.gov.ua/cashregs/check?fn=${data.fiscalReceiptNumber}&sum=${currentTotal}`,
          paymentMethod:
            paymentMethod === 'Card'
              ? 'БЕЗГОТІВКОВА (КАРТКА)'
              : paymentMethod === 'Certificate'
                ? 'СЕРТИФІКАТ'
                : 'ГОТІВКА',
          cashier: 'Касир #1: Бондаренко В.'
        };
        setIssuedReceipt(receipt);

        if (paymentMethod === 'Cash') {
          setCashInDrawer((prev) => prev + currentTotal);
        }

        const newPaidAmount = selectedOrder.paidAmount + currentTotal;
        if (!splitMode || newPaidAmount >= selectedOrder.totalAmount) {
          setOrders((prev) => prev.filter((o) => o.id !== selectedOrder.id));
          setSelectedOrder(null);
          setSplitMode(false);
        } else {
          setPaidGuestKeys((prev) => ({
            ...prev,
            [selectedOrder.id]: [...(prev[selectedOrder.id] || []), activeGuest]
          }));
          const updated = { ...selectedOrder, paidAmount: newPaidAmount };
          setSelectedOrder(updated);
          setOrders((prev) => prev.map((o) => (o.id === updated.id ? updated : o)));
        }
      } else {
        setErrorMessage(data.compensationDetails || data.errorMessage || 'Збій фіскалізації. Компенсація виконана.');
      }
    } catch (err) {
      setErrorMessage('Помилка зʼєднання з сервером фіскалізації (5003) або замовлень (5002).');
      console.error('Checkout error:', err);
    } finally {
      setIsProcessing(false);
    }
  };

  // Generate Z-Report
  const handleGenerateZReport = () => {
    const report = `
=============================================
             ФІСКАЛЬНИЙ Z-ЗВІТ № 0142
            ДПС УКРАЇНИ (ПРРО HoReCa)
=============================================
ТОВ "ГАСТРОНОМ РЕСТОРАНС ХОЛДИНГ"
Код ЄДРПОУ: 43928172 | ПН: 439281726541
м. Київ, вул. Хрещатик, 24
---------------------------------------------
ДАТА/ЧАС ЗАКРИТТЯ: ${new Date().toLocaleString('uk-UA')}
ЗМІНА: 1  |  КАСИР: Бондаренко В.
---------------------------------------------
ГОТІВКА В КАСІ:            ${cashInDrawer.toFixed(2)} ₴
ВІДКРИТИХ ЧЕКІВ У ЗАЛІ:     ${orders.length}
---------------------------------------------
ФІСКАЛЬНИЙ БЛОК: СИНХРОНІЗОВАНО З ДПС
КВИТАНЦІЯ ДПС № 84729182 ПІДТВЕРДЖЕНА
=============================================
`;
    setShiftZReport(report);
  };

  const visibleOrders = statusFilter === 'ready'
    ? orders.filter((o) => o.status === 'Ready' || o.status === 'Served')
    : orders;

  const readyCount = orders.filter((o) => o.status === 'Ready' || o.status === 'Served').length;

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100vh', backgroundColor: 'transparent' }}>
      {/* Top POS Header */}
      <header style={{
        display: 'flex', alignItems: 'center', justifyContent: 'space-between',
        padding: '12px 24px', backgroundColor: 'rgba(15, 23, 42, 0.85)',
        backdropFilter: 'blur(12px)', borderBottom: '1px solid rgba(148, 163, 184, 0.18)',
        boxShadow: '0 4px 20px rgba(0, 0, 0, 0.3)'
      }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: '12px' }}>
          <Receipt size={26} color="#38bdf8" />
          <h1 style={{ fontSize: '18px', fontWeight: 'bold', margin: 0, color: '#f8fafc' }}>
            Стаціонарний POS-термінал Касира (Touch & Desktop)
          </h1>
          <span style={{ fontSize: '12px', backgroundColor: '#0369a1', color: '#e0f2fe', padding: '3px 8px', borderRadius: '4px' }}>
            ПРРО ДПС Активний
          </span>
          <span style={{
            fontSize: '12px', fontWeight: 'bold', padding: '3px 8px', borderRadius: '4px',
            backgroundColor: isConnected ? '#065f46' : '#78350f',
            color: isConnected ? '#6ee7b7' : '#fde68a',
            display: 'flex', alignItems: 'center', gap: '4px'
          }}>
            <Wifi size={12} /> {isConnected ? 'SignalR Живий' : 'Очікування'}
          </span>
        </div>

        <div style={{ display: 'flex', alignItems: 'center', gap: '14px' }}>
          <div style={{ fontSize: '13px', color: '#94a3b8' }}>
            Готівка в шухляді: <strong style={{ color: '#4ade80' }}>{cashInDrawer} ₴</strong>
          </div>
          <button
            onClick={() => fetchOpenOrders()}
            style={{
              display: 'flex', alignItems: 'center', gap: '6px',
              backgroundColor: '#334155', color: '#e2e8f0', border: 'none',
              padding: '6px 12px', borderRadius: '6px', fontSize: '13px', cursor: 'pointer'
            }}
          >
            <RefreshCw size={14} /> Оновити
          </button>
          <button
            onClick={togglePrroSimulation}
            style={{
              display: 'flex', alignItems: 'center', gap: '6px',
              backgroundColor: isPrroSimulatedError ? '#b91c1c' : '#334155',
              color: isPrroSimulatedError ? '#fecdd3' : '#e2e8f0',
              border: isPrroSimulatedError ? '1px solid #ef4444' : '1px solid transparent',
              padding: '6px 12px', borderRadius: '6px', fontSize: '12px', fontWeight: 'bold', cursor: 'pointer'
            }}
          >
            {isPrroSimulatedError ? '🔴 Збій ПРРО УВІМКНЕНО (Сага Refund)' : '⚡ Тест: Збій ПРРО'}
          </button>
          <button
            onClick={handleGenerateZReport}
            style={{
              display: 'flex', alignItems: 'center', gap: '6px',
              backgroundColor: '#4338ca', color: '#fff', border: 'none',
              padding: '6px 14px', borderRadius: '6px', fontSize: '13px', fontWeight: 'bold', cursor: 'pointer'
            }}
          >
            <FileText size={15} /> Z-Звіт Зміни
          </button>
        </div>
      </header>

      {/* Main Cashier Workspace */}
      <div style={{ display: 'flex', flex: 1, overflow: 'hidden' }}>
        {/* Left Pane: Open Orders List */}
        <section style={{ width: '310px', backgroundColor: '#0f172a', borderRight: '1px solid #334155', display: 'flex', flexDirection: 'column' }}>
          <div style={{ padding: '12px 14px', borderBottom: '1px solid #334155' }}>
            <div style={{ fontWeight: 'bold', fontSize: '13px', color: '#94a3b8', marginBottom: '8px' }}>
              ВІДКРИТІ ЧЕКИ ЗАЛУ ({orders.length})
            </div>
            <div style={{ display: 'flex', gap: '6px' }}>
              <button
                onClick={() => setStatusFilter('all')}
                style={{
                  flex: 1, padding: '6px 8px', borderRadius: '6px', border: 'none', fontSize: '11px', fontWeight: 'bold', cursor: 'pointer',
                  backgroundColor: statusFilter === 'all' ? '#0284c7' : '#1e293b', color: '#fff'
                }}
              >
                Усі ({orders.length})
              </button>
              <button
                onClick={() => setStatusFilter('ready')}
                style={{
                  flex: 1, padding: '6px 8px', borderRadius: '6px', border: 'none', fontSize: '11px', fontWeight: 'bold', cursor: 'pointer',
                  backgroundColor: statusFilter === 'ready' ? '#15803d' : '#1e293b', color: '#fff'
                }}
              >
                Видані / Готові ({readyCount})
              </button>
            </div>
          </div>

          <div style={{ flex: 1, overflowY: 'auto', padding: '10px' }}>
            {visibleOrders.length === 0 ? (
              <div style={{ textAlign: 'center', color: '#64748b', marginTop: '30px', fontSize: '13px', padding: '0 12px' }}>
                Відкритих замовлень немає. Створіть замовлення на планшеті офіціанта або зачекайте видачі з KDS.
              </div>
            ) : (
              visibleOrders.map((o) => {
                const remaining = Math.max(0, o.totalAmount - o.paidAmount);
                const isSelected = selectedOrder?.id === o.id;
                const badge = STATUS_BADGE[o.status] || STATUS_BADGE.Created;

                return (
                  <div
                    key={o.id}
                    onClick={() => { setSelectedOrder(o); setIssuedReceipt(null); setErrorMessage(null); }}
                    style={{
                      padding: '12px', borderRadius: '8px', marginBottom: '8px',
                      backgroundColor: isSelected ? '#1e3a8a' : '#1e293b',
                      border: isSelected ? '2px solid #38bdf8' : '1px solid #334155',
                      cursor: 'pointer'
                    }}
                  >
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', fontWeight: 'bold' }}>
                      <span style={{ color: '#fff' }}>Стіл #{o.tableNumber}</span>
                      <span style={{ color: '#4ade80' }}>{remaining} ₴</span>
                    </div>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', fontSize: '11px', color: '#94a3b8', marginTop: '6px' }}>
                      <span>#{o.id.slice(0, 8)} ({o.createdAt})</span>
                      <span style={{
                        padding: '2px 6px', borderRadius: '4px', fontWeight: 'bold',
                        backgroundColor: badge.bg, color: badge.color
                      }}>
                        {badge.label}
                      </span>
                    </div>
                  </div>
                );
              })
            )}
          </div>
        </section>

        {/* Middle Pane: Check Breakdown & Split Check Control */}
        <section style={{ flex: '1 1 45%', display: 'flex', flexDirection: 'column', backgroundColor: '#111827', borderRight: '1px solid #334155' }}>
          {selectedOrder ? (
            <>
              {/* Check Header & Split Controls */}
              <div style={{
                padding: '14px', backgroundColor: '#1e293b', borderBottom: '1px solid #334155',
                display: 'flex', justifyContent: 'space-between', alignItems: 'center'
              }}>
                <div>
                  <h3 style={{ margin: 0, fontSize: '16px', color: '#fff' }}>
                    Стіл #{selectedOrder.tableNumber} (#{selectedOrder.id.slice(0, 8)})
                  </h3>
                  <span style={{ fontSize: '12px', color: '#94a3b8' }}>
                    Офіціант: {selectedOrder.waiter} • Статус: {STATUS_BADGE[selectedOrder.status]?.label}
                  </span>
                </div>

                {/* Split Check Toggle */}
                <button
                  onClick={() => setSplitMode((prev) => !prev)}
                  style={{
                    display: 'flex', alignItems: 'center', gap: '6px',
                    backgroundColor: splitMode ? '#ea580c' : '#334155',
                    color: '#fff', border: 'none', padding: '8px 14px',
                    borderRadius: '6px', fontSize: '13px', fontWeight: 'bold', cursor: 'pointer'
                  }}
                >
                  <Split size={16} />
                  {splitMode ? 'Режим Split УВІМК' : 'Розбити чек (Split)'}
                </button>
              </div>

              {/* Guest Tabs if Split Mode */}
              {splitMode && (
                <div style={{ display: 'flex', gap: '8px', padding: '10px 14px', backgroundColor: '#1e293b', borderBottom: '1px solid #334155' }}>
                  {[1, 2, 3].map((g) => {
                    const isPaid = paidGuestsForSelected.includes(g);
                    return (
                      <button
                        key={g}
                        disabled={isPaid}
                        onClick={() => setActiveGuest(g)}
                        style={{
                          padding: '6px 14px', borderRadius: '6px', border: 'none', fontSize: '13px', fontWeight: 'bold', cursor: 'pointer',
                          backgroundColor: isPaid ? '#064e3b' : activeGuest === g ? '#ea580c' : '#0f172a',
                          color: '#fff', opacity: isPaid ? 0.7 : 1
                        }}
                      >
                        Гість #{g} {isPaid ? '(Сплачено)' : `(${selectedOrder.items.filter((i) => i.guestNumber === g).length} поз.)`}
                      </button>
                    );
                  })}
                </div>
              )}

              {/* Items List */}
              <div style={{ flex: 1, overflowY: 'auto', padding: '14px' }}>
                {displayedItems.map((item) => (
                  <div
                    key={item.id}
                    style={{
                      display: 'flex', justifyContent: 'space-between', alignItems: 'center',
                      padding: '12px', backgroundColor: '#1e293b', borderRadius: '8px',
                      marginBottom: '8px', border: '1px solid #334155'
                    }}
                  >
                    <div>
                      <div style={{ fontWeight: '600', color: '#fff', fontSize: '14px' }}>{item.name}</div>
                      <div style={{ fontSize: '12px', color: '#94a3b8', marginTop: '2px' }}>
                        {item.price} ₴ × {item.quantity} = <strong style={{ color: '#4ade80' }}>{item.price * item.quantity} ₴</strong>
                      </div>
                    </div>

                    {splitMode && (
                      <div style={{ display: 'flex', alignItems: 'center', gap: '6px' }}>
                        <span style={{ fontSize: '11px', color: '#94a3b8' }}>Перемістити:</span>
                        {[1, 2, 3].map((g) => (
                          <button
                            key={g}
                            disabled={item.guestNumber === g || paidGuestsForSelected.includes(g)}
                            onClick={() => handleAssignGuest(item.id, g)}
                            style={{
                              padding: '4px 8px', borderRadius: '4px', border: 'none', fontSize: '11px', fontWeight: 'bold', cursor: 'pointer',
                              backgroundColor: item.guestNumber === g ? '#475569' : '#0284c7',
                              color: '#fff'
                            }}
                          >
                            Гість {g}
                          </button>
                        ))}
                      </div>
                    )}
                  </div>
                ))}
              </div>

              {/* Total Summary */}
              <div style={{ padding: '16px', backgroundColor: '#1e293b', borderTop: '1px solid #334155' }}>
                {selectedOrder.paidAmount > 0 && (
                  <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: '6px', fontSize: '14px', color: '#fbbf24' }}>
                    <span>Сплачено раніше:</span>
                    <span>-{selectedOrder.paidAmount.toFixed(2)} ₴</span>
                  </div>
                )}
                <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: '6px', fontSize: '14px', color: '#94a3b8' }}>
                  <span>Сума без ПДВ:</span>
                  <span>{(currentTotal - currentVat).toFixed(2)} ₴</span>
                </div>
                <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: '8px', fontSize: '14px', color: '#94a3b8' }}>
                  <span>ПДВ 20% (А):</span>
                  <span>{currentVat.toFixed(2)} ₴</span>
                </div>
                <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '20px', fontWeight: 'bold', color: '#fff' }}>
                  <span>{splitMode ? `До сплати (Гість #${activeGuest}):` : 'Загалом до сплати:'}</span>
                  <span style={{ color: '#4ade80' }}>{currentTotal} ₴</span>
                </div>
              </div>
            </>
          ) : (
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', height: '100%', color: '#64748b' }}>
              Оберіть чек зі списку ліворуч для оплати або розбиття
            </div>
          )}
        </section>

        {/* Right Pane: Fast Payment & Fiscal Receipt */}
        <section style={{ flex: '1 1 35%', display: 'flex', flexDirection: 'column', backgroundColor: '#0f172a', padding: '16px' }}>
          {selectedOrder && (
            <>
              <h3 style={{ fontSize: '16px', fontWeight: 'bold', marginBottom: '14px', color: '#fff' }}>
                Панель розрахунку (Сага чекауту)
              </h3>

              {/* Payment Methods */}
              <div style={{ display: 'grid', gridTemplateColumns: 'repeat(3, 1fr)', gap: '10px', marginBottom: '16px' }}>
                <button
                  onClick={() => setPaymentMethod('Card')}
                  style={{
                    padding: '14px 8px', borderRadius: '8px', border: 'none', cursor: 'pointer',
                    backgroundColor: paymentMethod === 'Card' ? '#2563eb' : '#1e293b',
                    color: '#fff', fontWeight: 'bold', display: 'flex', flexDirection: 'column',
                    alignItems: 'center', gap: '6px'
                  }}
                >
                  <CreditCard size={22} />
                  <span>Картка</span>
                </button>
                <button
                  onClick={() => setPaymentMethod('Cash')}
                  style={{
                    padding: '14px 8px', borderRadius: '8px', border: 'none', cursor: 'pointer',
                    backgroundColor: paymentMethod === 'Cash' ? '#16a34a' : '#1e293b',
                    color: '#fff', fontWeight: 'bold', display: 'flex', flexDirection: 'column',
                    alignItems: 'center', gap: '6px'
                  }}
                >
                  <Banknote size={22} />
                  <span>Готівка</span>
                </button>
                <button
                  onClick={() => setPaymentMethod('Certificate')}
                  style={{
                    padding: '14px 8px', borderRadius: '8px', border: 'none', cursor: 'pointer',
                    backgroundColor: paymentMethod === 'Certificate' ? '#9333ea' : '#1e293b',
                    color: '#fff', fontWeight: 'bold', display: 'flex', flexDirection: 'column',
                    alignItems: 'center', gap: '6px'
                  }}
                >
                  <Gift size={22} />
                  <span>Сертифікат</span>
                </button>
              </div>

              {/* Cash Tendered Calculator if Cash */}
              {paymentMethod === 'Cash' && (
                <div style={{ backgroundColor: '#1e293b', padding: '12px', borderRadius: '8px', marginBottom: '14px' }}>
                  <div style={{ fontSize: '13px', color: '#94a3b8', marginBottom: '8px' }}>Швидкі купюри:</div>
                  <div style={{ display: 'flex', gap: '6px', marginBottom: '10px' }}>
                    {[100, 200, 500, 1000].map((nominal) => (
                      <button
                        key={nominal}
                        onClick={() => setCashTendered(nominal)}
                        style={{
                          flex: 1, padding: '8px 0', backgroundColor: '#334155', color: '#fff',
                          border: 'none', borderRadius: '4px', fontWeight: 'bold', fontSize: '13px', cursor: 'pointer'
                        }}
                      >
                        {nominal} ₴
                      </button>
                    ))}
                  </div>
                  <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '14px', color: '#e2e8f0' }}>
                    <span>Отримано: <strong>{cashTendered} ₴</strong></span>
                    <span>Решта: <strong style={{ color: '#4ade80' }}>{changeDue} ₴</strong></span>
                  </div>
                </div>
              )}

              {/* Action Button: Pay & Fiscalize */}
              <button
                disabled={isProcessing || currentTotal <= 0}
                onClick={handlePayAndFiscalize}
                style={{
                  width: '100%', padding: '16px', borderRadius: '8px', border: 'none', cursor: 'pointer',
                  backgroundColor: isProcessing || currentTotal <= 0 ? '#475569' : '#0284c7',
                  color: '#fff', fontSize: '16px', fontWeight: 'bold',
                  display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '8px'
                }}
              >
                {isProcessing ? 'Виконується Сага (Платіж -> ПРРО -> Склад)...' : `Провести оплату (${currentTotal} ₴)`}
              </button>

              {errorMessage && (
                <div style={{
                  marginTop: '12px', padding: '10px', borderRadius: '6px',
                  backgroundColor: '#881337', color: '#fecdd3', fontSize: '13px',
                  display: 'flex', alignItems: 'center', gap: '8px'
                }}>
                  <AlertTriangle size={16} />
                  {errorMessage}
                </div>
              )}
            </>
          )}

          {/* Fiscal Receipt Output Preview */}
          {issuedReceipt && (
            <div style={{
              marginTop: '16px', padding: '16px', backgroundColor: '#f8fafc',
              color: '#0f172a', borderRadius: '8px', fontFamily: 'monospace',
              fontSize: '12px', boxShadow: '0 4px 6px rgba(0,0,0,0.3)',
              maxHeight: '380px', overflowY: 'auto'
            }}>
              <div style={{ textAlign: 'center', fontWeight: 'bold', fontSize: '14px', marginBottom: '4px' }}>
                ФІСКАЛЬНИЙ ЧЕК ПРРО
              </div>
              <div style={{ textAlign: 'center', fontSize: '11px', color: '#475569', marginBottom: '8px' }}>
                ТОВ "ГАСТРОНОМ ХОЛДИНГ" | ПН: 439281726541
              </div>
              <hr style={{ borderTop: '1px dashed #94a3b8', margin: '6px 0' }} />
              <div style={{ display: 'flex', justifyContent: 'space-between', fontWeight: 'bold' }}>
                <span>СУМА:</span>
                <span>{issuedReceipt.sum.toFixed(2)} ₴</span>
              </div>
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '11px', color: '#475569' }}>
                <span>В т.ч. ПДВ 20% (А):</span>
                <span>{issuedReceipt.vat.toFixed(2)} ₴</span>
              </div>
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '11px', color: '#475569' }}>
                <span>Форма оплати:</span>
                <span>{issuedReceipt.paymentMethod}</span>
              </div>
              <hr style={{ borderTop: '1px dashed #94a3b8', margin: '6px 0' }} />
              <div>ФН Чека: <strong>{issuedReceipt.fiscalNumber}</strong></div>
              <div>Дата: {issuedReceipt.date}</div>
              <div>{issuedReceipt.cashier}</div>
              <div style={{ marginTop: '8px', padding: '8px', backgroundColor: '#e2e8f0', borderRadius: '4px', textAlign: 'center' }}>
                <a
                  href={issuedReceipt.verificationUrl}
                  target="_blank"
                  rel="noreferrer"
                  style={{ color: '#0369a1', textDecoration: 'underline', fontWeight: 'bold', display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '4px' }}
                >
                  <ShieldCheck size={14} /> Перевірити в ДПС cabinet.tax.gov.ua
                </a>
              </div>
            </div>
          )}
        </section>
      </div>

      {/* Z-Report Modal */}
      {shiftZReport && (
        <div style={{
          position: 'fixed', inset: 0, backgroundColor: 'rgba(0,0,0,0.7)',
          display: 'flex', alignItems: 'center', justifyContent: 'center', zIndex: 60
        }}>
          <div style={{
            backgroundColor: '#1e293b', borderRadius: '10px', padding: '24px',
            maxWidth: '520px', width: '90%', border: '1px solid #475569'
          }}>
            <h3 style={{ margin: '0 0 12px', color: '#fff', fontSize: '18px' }}>
              Денний Z-Звіт (Фіскальне закриття зміни)
            </h3>
            <pre style={{
              backgroundColor: '#0f172a', padding: '16px', borderRadius: '6px',
              color: '#38bdf8', fontSize: '11px', overflowX: 'auto', maxHeight: '350px'
            }}>
              {shiftZReport}
            </pre>
            <button
              onClick={() => setShiftZReport(null)}
              style={{
                width: '100%', marginTop: '14px', padding: '10px',
                backgroundColor: '#38bdf8', color: '#0f172a', fontWeight: 'bold',
                border: 'none', borderRadius: '6px', cursor: 'pointer'
              }}
            >
              Закрити Z-Звіт
            </button>
          </div>
        </div>
      )}
    </div>
  );
}
