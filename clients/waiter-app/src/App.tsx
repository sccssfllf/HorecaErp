import React, { useState, useEffect, useCallback, useRef } from 'react';
import * as signalR from '@microsoft/signalr';
import { db, initLocalMenu, INITIAL_MENU } from './db/waiterDb';
import { generateUuid, ORSet, ORSetElement, ORSetState } from './crdt/ORSet';
import { OrderItem, Dish, OrderStatus, OrderSummaryDto, OrderRecord } from './types';
import { queueOrderSync, flushSyncQueue, syncOrderDirectly } from './services/syncService';
import {
  WAITER_PROFILES,
  WaiterProfile,
  getInitialWaiterProfile,
  saveWaiterProfile,
  getClientIdForProfile
} from './services/waiterProfile';
import {
  Wifi, WifiOff, RefreshCw, Send, Trash2,
  Utensils, Coffee, ChevronLeft, CheckCircle2
} from 'lucide-react';

type TableUiStatus = 'Free' | 'Draft' | 'OfflineQueued' | 'Created' | 'Cooking' | 'Ready' | 'Served';

interface TableState {
  number: number;
  orderId?: string;
  status: TableUiStatus;
  itemCount: number;
  totalAmount: number;
}

const TABLE_NUMBERS = Array.from({ length: 12 }, (_, i) => i + 1);

function mapOrderToTableUiStatus(order: OrderRecord | undefined, isQueued: boolean): TableUiStatus {
  if (!order) return 'Free';
  if (isQueued) return 'OfflineQueued';
  if (!order.synced) return 'Draft';
  switch (order.status) {
    case 'InCooking':
      return 'Cooking';
    case 'Ready':
      return 'Ready';
    case 'Served':
      return 'Served';
    default:
      return 'Created';
  }
}

export function App() {
  const [tables, setTables] = useState<TableState[]>(
    TABLE_NUMBERS.map((n) => ({ number: n, status: 'Free', itemCount: 0, totalAmount: 0 }))
  );

  const [activeTable, setActiveTable] = useState<number | null>(null);
  const [currentOrderId, setCurrentOrderId] = useState<string>('');
  const [currentOrderStatus, setCurrentOrderStatus] = useState<OrderStatus>('Created');
  const [isCurrentOrderSynced, setIsCurrentOrderSynced] = useState<boolean>(false);
  const [orderCrdt, setOrderCrdt] = useState<ORSet<OrderItem>>(new ORSet());
  const [categories, setCategories] = useState<string[]>(() =>
    Array.from(new Set(INITIAL_MENU.map((i) => i.category)))
  );
  const [menuItems, setMenuItems] = useState<Dish[]>(INITIAL_MENU);
  const [selectedCategory, setSelectedCategory] = useState<string>('Бургери');
  const [isOnline, setIsOnline] = useState<boolean>(navigator.onLine);
  const [simulatedOffline, setSimulatedOffline] = useState<boolean>(false);
  const [pendingSyncCount, setPendingSyncCount] = useState<number>(0);
  const [selectedDishForModifier, setSelectedDishForModifier] = useState<Dish | null>(null);
  const [selectedModifiers, setSelectedModifiers] = useState<string[]>([]);
  const [itemNote, setItemNote] = useState<string>('');
  const [toastMessage, setToastMessage] = useState<string | null>(null);
  const [isSending, setIsSending] = useState<boolean>(false);
  const [waiterProfile, setWaiterProfile] = useState<WaiterProfile>(getInitialWaiterProfile);

  const activeClientId = getClientIdForProfile(waiterProfile.id);

  const handleSwitchWaiterProfile = (profile: WaiterProfile) => {
    saveWaiterProfile(profile.id);
    setWaiterProfile(profile);
    showToast(`Активний профіль: ${profile.name} (Картка #${profile.cardNumber})`);
  };

  const activeTableRef = useRef<number | null>(activeTable);
  const currentOrderIdRef = useRef<string>(currentOrderId);
  const effectiveOnline = isOnline && !simulatedOffline;
  const effectiveOnlineRef = useRef<boolean>(effectiveOnline);

  useEffect(() => {
    activeTableRef.current = activeTable;
  }, [activeTable]);

  useEffect(() => {
    currentOrderIdRef.current = currentOrderId;
  }, [currentOrderId]);

  useEffect(() => {
    effectiveOnlineRef.current = effectiveOnline;
  }, [effectiveOnline]);

  const showToast = useCallback((msg: string) => {
    setToastMessage(msg);
    setTimeout(() => {
      setToastMessage((prev) => (prev === msg ? null : prev));
    }, 3500);
  }, []);

  const rebuildTablesFromDb = useCallback(async () => {
    const [allOrders, allQueue] = await Promise.all([db.orders.toArray(), db.syncQueue.toArray()]);
    setPendingSyncCount(allQueue.length);

    const queuedOrderIds = new Set(allQueue.map((q) => q.orderId));
    const ordersByTable = new Map<number, OrderRecord>();

    for (const o of allOrders) {
      if (o.status === 'Paid' || o.status === 'Cancelled') continue;
      const visibleCount = new ORSet(o.crdtState).getVisibleElements().length;
      if (visibleCount === 0 && !o.synced && !queuedOrderIds.has(o.orderId)) continue;
      const existing = ordersByTable.get(o.tableNumber);
      if (!existing || o.updatedAt > existing.updatedAt) {
        ordersByTable.set(o.tableNumber, o);
      }
    }

    setTables(
      TABLE_NUMBERS.map((num) => {
        const order = ordersByTable.get(num);
        if (!order) {
          return { number: num, status: 'Free', itemCount: 0, totalAmount: 0 };
        }
        const visible = new ORSet(order.crdtState).getVisibleElements();
        const total = visible.reduce((acc, el) => acc + el.value.unitPrice * el.value.quantity, 0);
        return {
          number: num,
          orderId: order.orderId,
          status: mapOrderToTableUiStatus(order, queuedOrderIds.has(order.orderId)),
          itemCount: visible.length,
          totalAmount: total
        };
      })
    );
  }, []);

  const syncActiveOrdersFromServer = useCallback(async () => {
    if (!effectiveOnlineRef.current) {
      await rebuildTablesFromDb();
      return;
    }

    try {
      const response = await fetch('/api/orders');
      if (!response.ok) {
        await rebuildTablesFromDb();
        return;
      }

      const serverOrders: OrderSummaryDto[] = await response.json();
      const serverOrderIds = new Set(serverOrders.map((s) => s.orderId));

      const [localOrders, queueItems] = await Promise.all([db.orders.toArray(), db.syncQueue.toArray()]);
      const queuedOrderIds = new Set(queueItems.map((q) => q.orderId));

      // Remove already-synced local orders that have been Paid or Cancelled on server
      const completedLocalIds = localOrders
        .filter((lo) => lo.synced && !serverOrderIds.has(lo.orderId) && !queuedOrderIds.has(lo.orderId))
        .map((lo) => lo.orderId);

      if (completedLocalIds.length > 0) {
        await db.orders.bulkDelete(completedLocalIds);
      }

      // Upsert active server orders into IndexedDB cleanly
      for (const s of serverOrders) {
        const existingLocal = await db.orders.get(s.orderId);
        let nextState: ORSetState<OrderItem>;

        if (queuedOrderIds.has(s.orderId) && existingLocal) {
          const merged = new ORSet<OrderItem>(existingLocal.crdtState);
          merged.applyState({ addSet: s.visibleItems, removeSet: [] });
          nextState = merged.getState();
        } else {
          nextState = { addSet: s.visibleItems, removeSet: [] };
        }

        await db.orders.put({
          orderId: s.orderId,
          tableNumber: s.tableNumber,
          waiterId: s.waiterId,
          status: s.status,
          crdtState: nextState,
          totalAmount: s.totalAmount,
          synced: !queuedOrderIds.has(s.orderId),
          updatedAt: Date.parse(s.updatedAt) || Date.now()
        });

        if (currentOrderIdRef.current === s.orderId) {
          setOrderCrdt(new ORSet<OrderItem>(nextState));
          setCurrentOrderStatus(s.status);
          setIsCurrentOrderSynced(!queuedOrderIds.has(s.orderId));
        }
      }
    } catch (err) {
      console.warn('Server order refresh skipped (offline or starting up):', err);
    }

    await rebuildTablesFromDb();
  }, [rebuildTablesFromDb]);

  // Apply real-time SignalR push for a single order
  const handleIncomingServerOrder = useCallback(async (dto: OrderSummaryDto) => {
    if (!effectiveOnlineRef.current) return;

    const hasPending = (await db.syncQueue.where('orderId').equals(dto.orderId).count()) > 0;

    if (dto.status === 'Paid' || dto.status === 'Cancelled') {
      if (!hasPending) {
        await db.orders.delete(dto.orderId);
      }
      if (currentOrderIdRef.current === dto.orderId) {
        setActiveTable(null);
        setCurrentOrderId('');
        showToast(
          dto.status === 'Paid'
            ? `Стіл #${dto.tableNumber}: рахунок оплачено на касі!`
            : `Стіл #${dto.tableNumber}: замовлення скасовано.`
        );
      }
      await rebuildTablesFromDb();
      return;
    }

    const existingLocal = await db.orders.get(dto.orderId);
    let nextState: ORSetState<OrderItem>;
    if (hasPending && existingLocal) {
      const merged = new ORSet<OrderItem>(existingLocal.crdtState);
      merged.applyState({ addSet: dto.visibleItems, removeSet: [] });
      nextState = merged.getState();
    } else {
      nextState = { addSet: dto.visibleItems, removeSet: [] };
    }

    await db.orders.put({
      orderId: dto.orderId,
      tableNumber: dto.tableNumber,
      waiterId: dto.waiterId,
      status: dto.status,
      crdtState: nextState,
      totalAmount: dto.totalAmount,
      synced: !hasPending,
      updatedAt: Date.parse(dto.updatedAt) || Date.now()
    });

    if (currentOrderIdRef.current === dto.orderId) {
      setOrderCrdt(new ORSet<OrderItem>(nextState));
      setCurrentOrderStatus(dto.status);
      setIsCurrentOrderSynced(!hasPending);
    } else if (dto.status === 'Ready') {
      showToast(`Стіл #${dto.tableNumber} готовий до видачі!`);
    }

    await rebuildTablesFromDb();
  }, [rebuildTablesFromDb, showToast]);

  // Initial setup: menu, cleanup legacy entries, initial sync & browser online/offline events
  useEffect(() => {
    let mounted = true;
    initLocalMenu()
      .then(async () => {
        if (!mounted) return;
        const items = await db.menu.toArray();
        if (items.length > 0) {
          setMenuItems(items);
          setCategories(Array.from(new Set(items.map((i) => i.category))));
        }
        await syncActiveOrdersFromServer();
      })
      .catch(async (err) => {
        console.warn('Menu IndexedDB init warning (using built-in menu fallback):', err);
        if (mounted) {
          await syncActiveOrdersFromServer();
        }
      });

    const handleOnline = () => setIsOnline(true);
    const handleOffline = () => setIsOnline(false);

    window.addEventListener('online', handleOnline);
    window.addEventListener('offline', handleOffline);

    return () => {
      mounted = false;
      window.removeEventListener('online', handleOnline);
      window.removeEventListener('offline', handleOffline);
    };
  }, [syncActiveOrdersFromServer]);

  // SignalR connection & automatic CRDT flush whenever effectiveOnline becomes true
  useEffect(() => {
    if (!effectiveOnline) {
      return;
    }

    let cancelled = false;
    let retryTimer: ReturnType<typeof setTimeout> | null = null;

    const hubConnection = new signalR.HubConnectionBuilder()
      .withUrl('/hubs/orders')
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Warning)
      .build();

    hubConnection.on('OrderCreated', (dto: OrderSummaryDto) => {
      if (!cancelled) handleIncomingServerOrder(dto);
    });

    hubConnection.on('OrderUpdated', (dto: OrderSummaryDto) => {
      if (!cancelled) handleIncomingServerOrder(dto);
    });

    hubConnection.onreconnected(() => {
      if (!cancelled) {
        flushSyncQueue(effectiveOnlineRef.current).then((res) => {
          const remapped = res.remappedOrderIds[currentOrderIdRef.current];
          if (remapped) {
            currentOrderIdRef.current = remapped;
            setCurrentOrderId(remapped);
          }
          syncActiveOrdersFromServer();
        });
      }
    });

    const connectWithRetry = async () => {
      if (cancelled) return;
      const res = await flushSyncQueue(effectiveOnlineRef.current);
      if (res.synced > 0 && !cancelled) {
        const remapped = res.remappedOrderIds[currentOrderIdRef.current];
        if (remapped) {
          currentOrderIdRef.current = remapped;
          setCurrentOrderId(remapped);
        }
        showToast(`Синхронізовано офлайн-замовлень: ${res.synced}`);
      }
      if (!cancelled) {
        await syncActiveOrdersFromServer();
      }
      if (cancelled) return;

      try {
        if (hubConnection.state === signalR.HubConnectionState.Disconnected) {
          await hubConnection.start();
        }
      } catch {
        if (!cancelled) {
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
  }, [effectiveOnline, handleIncomingServerOrder, showToast, syncActiveOrdersFromServer]);

  // Periodic retry for queued offline mutations if network/server was temporarily unreachable
  useEffect(() => {
    if (!effectiveOnline || pendingSyncCount === 0) return;
    const timer = setInterval(() => {
      flushSyncQueue(effectiveOnlineRef.current).then((res) => {
        if (res.synced > 0) {
          const remapped = res.remappedOrderIds[currentOrderIdRef.current];
          if (remapped) {
            currentOrderIdRef.current = remapped;
            setCurrentOrderId(remapped);
          }
          syncActiveOrdersFromServer();
        }
      });
    }, 5000);
    return () => clearInterval(timer);
  }, [effectiveOnline, pendingSyncCount, syncActiveOrdersFromServer]);

  // Open or create order for selected table
  const handleSelectTable = async (tableNum: number) => {
    setActiveTable(tableNum);
    const existingTable = tables.find((t) => t.number === tableNum);

    let orderId = existingTable?.orderId;
    if (!orderId) {
      orderId = generateUuid();
    }
    setCurrentOrderId(orderId);

    const savedOrder = await db.orders.get(orderId);
    if (savedOrder) {
      setOrderCrdt(new ORSet(savedOrder.crdtState));
      setCurrentOrderStatus(savedOrder.status);
      setIsCurrentOrderSynced(savedOrder.synced);
    } else {
      const newCrdt = new ORSet<OrderItem>();
      setOrderCrdt(newCrdt);
      setCurrentOrderStatus('Created');
      setIsCurrentOrderSynced(false);
    }
  };

  // Return to floor map (prune empty unsaved draft cleanly)
  const handleBackToTables = async () => {
    if (currentOrderId && !isCurrentOrderSynced && orderCrdt.getVisibleElements().length === 0) {
      await db.orders.delete(currentOrderId);
    }
    setActiveTable(null);
    setCurrentOrderId('');
    await rebuildTablesFromDb();
  };

  // Add Item to CRDT OR-Set
  const handleAddItem = async (dish: Dish, modifiers: string[] = [], note: string = '') => {
    if (!activeTable || !currentOrderId) return;

    const item: OrderItem = {
      dishId: dish.id,
      dishName: dish.name,
      quantity: 1,
      unitPrice: dish.price,
      station: dish.station,
      modifiers: modifiers.length > 0 ? modifiers : undefined,
      note: note || undefined
    };

    const nextCrdt = orderCrdt.clone();
    nextCrdt.add(item, activeClientId);
    const newState = nextCrdt.getState();
    setOrderCrdt(nextCrdt);

    const visible = nextCrdt.getVisibleElements();
    const totalAmount = visible.reduce((acc, v) => acc + v.value.unitPrice * v.value.quantity, 0);

    await db.orders.put({
      orderId: currentOrderId,
      tableNumber: activeTable,
      waiterId: waiterProfile.name,
      status: currentOrderStatus,
      crdtState: newState,
      totalAmount,
      synced: isCurrentOrderSynced,
      updatedAt: Date.now()
    });

    // If order is already on server, immediately push incremental CRDT update (or queue when offline)
    if (isCurrentOrderSynced) {
      await queueOrderSync(currentOrderId, newState, activeTable, waiterProfile.name, effectiveOnline, activeClientId);
    } else if (!effectiveOnline) {
      // Save locally as draft; queue gets populated when clicking "Надіслати на кухню"
    }

    await rebuildTablesFromDb();
    setSelectedDishForModifier(null);
    setSelectedModifiers([]);
    setItemNote('');
  };

  // Remove item by CRDT Tag
  const handleRemoveItem = async (tag: string) => {
    if (!activeTable || !currentOrderId) return;

    const nextCrdt = orderCrdt.clone();
    nextCrdt.remove(tag);
    const newState = nextCrdt.getState();
    setOrderCrdt(nextCrdt);

    const visible = nextCrdt.getVisibleElements();
    const totalAmount = visible.reduce((acc, v) => acc + v.value.unitPrice * v.value.quantity, 0);

    await db.orders.put({
      orderId: currentOrderId,
      tableNumber: activeTable,
      waiterId: waiterProfile.name,
      status: currentOrderStatus,
      crdtState: newState,
      totalAmount,
      synced: isCurrentOrderSynced,
      updatedAt: Date.now()
    });

    if (isCurrentOrderSynced) {
      await queueOrderSync(currentOrderId, newState, activeTable, waiterProfile.name, effectiveOnline, activeClientId);
    }

    await rebuildTablesFromDb();
  };

  // Send Order to Kitchen (KDS)
  const handleSendToKitchen = async () => {
    if (!activeTable || !currentOrderId || orderCrdt.getVisibleElements().length === 0) return;

    setIsSending(true);
    const currentState = orderCrdt.getState();
    const totalAmount = orderCrdt
      .getVisibleElements()
      .reduce((acc, v) => acc + v.value.unitPrice * v.value.quantity, 0);

    try {
      await db.orders.put({
        orderId: currentOrderId,
        tableNumber: activeTable,
        waiterId: waiterProfile.name,
        status: currentOrderStatus,
        crdtState: currentState,
        totalAmount,
        synced: isCurrentOrderSynced,
        updatedAt: Date.now()
      });

      if (!effectiveOnline) {
        await queueOrderSync(currentOrderId, currentState, activeTable, waiterProfile.name, false, activeClientId);
        showToast(`Стіл #${activeTable}: збережено в офлайн-черзі IndexedDB CRDT!`);
      } else {
        const dto = await syncOrderDirectly(currentOrderId, currentState, activeTable, waiterProfile.name, activeClientId);
        if (dto) {
          setIsCurrentOrderSynced(true);
          await flushSyncQueue(effectiveOnline);
          showToast(`Стіл #${activeTable}: замовлення надіслано на кухню (KDS)!`);
        } else {
          await queueOrderSync(currentOrderId, currentState, activeTable, waiterProfile.name, false, activeClientId);
          showToast(`Сервер тимчасово недоступний — додано в офлайн-чергу CRDT.`);
        }
      }

      await rebuildTablesFromDb();
      setActiveTable(null);
      setCurrentOrderId('');
    } finally {
      setIsSending(false);
    }
  };

  const visibleItems = orderCrdt.getVisibleElements();
  const currentTotal = visibleItems.reduce((acc, v) => acc + v.value.unitPrice * v.value.quantity, 0);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100vh', backgroundColor: 'transparent' }}>
      {/* Top Header Bar */}
      <header style={{
        display: 'flex', alignItems: 'center', justifyContent: 'space-between',
        padding: '12px 20px', backgroundColor: 'rgba(15, 23, 42, 0.85)',
        backdropFilter: 'blur(12px)', borderBottom: '1px solid rgba(148, 163, 184, 0.18)',
        boxShadow: '0 4px 20px rgba(0, 0, 0, 0.25)'
      }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: '12px' }}>
          <Utensils size={24} color="#38bdf8" />
          <h1 style={{ fontSize: '18px', fontWeight: 'bold', margin: 0, color: '#f8fafc' }}>
            Планшет Офіціанта (PWA) | Стіл {activeTable ? `#${activeTable}` : '— Вибір столу'}
          </h1>
          <div style={{ display: 'flex', alignItems: 'center', gap: '4px', backgroundColor: '#0f172a', padding: '3px', borderRadius: '6px', border: '1px solid #334155' }}>
            {WAITER_PROFILES.map((profile) => {
              const isActive = profile.id === waiterProfile.id;
              return (
                <button
                  key={profile.id}
                  onClick={() => handleSwitchWaiterProfile(profile)}
                  style={{
                    padding: '4px 10px',
                    borderRadius: '4px',
                    border: 'none',
                    fontSize: '12px',
                    fontWeight: isActive ? 'bold' : 'normal',
                    backgroundColor: isActive ? profile.accentColor : 'transparent',
                    color: isActive ? '#ffffff' : '#94a3b8',
                    cursor: 'pointer'
                  }}
                >
                  {profile.name} (#{profile.cardNumber})
                </button>
              );
            })}
          </div>
        </div>

        {/* Connectivity and Offline-Simulation Controls */}
        <div style={{ display: 'flex', alignItems: 'center', gap: '14px' }}>
          <button
            onClick={() => setSimulatedOffline((prev) => !prev)}
            style={{
              padding: '6px 12px', borderRadius: '6px', fontSize: '12px', fontWeight: 'bold',
              border: 'none',
              backgroundColor: simulatedOffline ? '#e11d48' : '#334155',
              color: '#fff',
              cursor: 'pointer'
            }}
          >
            {simulatedOffline ? '🔴 Емуляція Офлайну УВІМК (Увімкнути Wi-Fi)' : 'Тест: Вимкнути Wi-Fi'}
          </button>

          <div style={{ display: 'flex', alignItems: 'center', gap: '6px', fontSize: '13px' }}>
            {effectiveOnline ? (
              <span style={{ color: '#4ade80', display: 'flex', alignItems: 'center', gap: '4px' }}>
                <Wifi size={16} /> Онлайн (NATS/SignalR)
              </span>
            ) : (
              <span style={{ color: '#fbbf24', display: 'flex', alignItems: 'center', gap: '4px' }}>
                <WifiOff size={16} /> Офлайн (IndexedDB CRDT)
              </span>
            )}
          </div>

          {pendingSyncCount > 0 && (
            <div style={{
              display: 'flex', alignItems: 'center', gap: '4px',
              backgroundColor: '#b45309', color: '#fff', padding: '4px 10px',
              borderRadius: '12px', fontSize: '12px', fontWeight: 'bold'
            }}>
              <RefreshCw size={12} className="animate-spin" />
              {pendingSyncCount} в черзі
            </div>
          )}
        </div>
      </header>

      {/* Non-blocking status toast */}
      {toastMessage && (
        <div style={{
          backgroundColor: '#065f46', color: '#d1fae5', padding: '10px 20px',
          display: 'flex', alignItems: 'center', gap: '8px', fontSize: '14px', fontWeight: '600',
          borderBottom: '1px solid #10b981'
        }}>
          <CheckCircle2 size={18} />
          {toastMessage}
        </div>
      )}

      {/* Main Tablet Layout */}
      {activeTable === null ? (
        /* Floor Map View */
        <main style={{ padding: '24px', overflowY: 'auto', flex: 1 }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '16px' }}>
            <h2 style={{ fontSize: '20px', fontWeight: '600', margin: 0, color: '#cbd5e1' }}>
              Карта столів ресторану
            </h2>
            <button
              onClick={() => syncActiveOrdersFromServer()}
              style={{
                display: 'flex', alignItems: 'center', gap: '6px',
                backgroundColor: '#334155', color: '#e2e8f0', border: 'none',
                padding: '6px 12px', borderRadius: '6px', fontSize: '13px', cursor: 'pointer'
              }}
            >
              <RefreshCw size={14} /> Оновити зал
            </button>
          </div>
          <div style={{
            display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(190px, 1fr))',
            gap: '16px'
          }}>
            {tables.map((t) => {
              let bg = '#1e293b';
              let badgeBg = '#475569';
              let statusLabel = 'Вільний';

              if (t.status === 'Draft') {
                bg = '#312e81';
                badgeBg = '#4f46e5';
                statusLabel = 'Чернетка';
              } else if (t.status === 'OfflineQueued') {
                bg = '#78350f';
                badgeBg = '#d97706';
                statusLabel = 'Офлайн черга';
              } else if (t.status === 'Created') {
                bg = '#1e3a8a';
                badgeBg = '#2563eb';
                statusLabel = 'На кухні';
              } else if (t.status === 'Cooking') {
                bg = '#713f12';
                badgeBg = '#ca8a04';
                statusLabel = 'Готується';
              } else if (t.status === 'Ready') {
                bg = '#064e3b';
                badgeBg = '#10b981';
                statusLabel = 'Готово до видачі!';
              } else if (t.status === 'Served') {
                bg = '#3b0764';
                badgeBg = '#9333ea';
                statusLabel = 'Видано (Рахунок)';
              }

              return (
                <div
                  key={t.number}
                  onClick={() => handleSelectTable(t.number)}
                  style={{
                    backgroundColor: bg,
                    border: t.status === 'Ready' ? '2px solid #34d399' : '1px solid rgba(255,255,255,0.12)',
                    borderRadius: '14px',
                    padding: '20px',
                    display: 'flex',
                    flexDirection: 'column',
                    justifyContent: 'space-between',
                    minHeight: '140px',
                    cursor: 'pointer',
                    transition: 'transform 0.15s ease, box-shadow 0.2s ease',
                    boxShadow: t.status === 'Ready'
                      ? '0 8px 24px rgba(16, 185, 129, 0.25)'
                      : '0 8px 20px rgba(0, 0, 0, 0.28)'
                  }}
                >
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '6px' }}>
                    <span style={{ fontSize: '22px', fontWeight: 'bold', color: '#fff' }}>
                      Стіл {t.number}
                    </span>
                    <span style={{
                      fontSize: '11px', fontWeight: 'bold', padding: '3px 8px',
                      borderRadius: '10px', backgroundColor: badgeBg, color: '#fff', textAlign: 'right'
                    }}>
                      {statusLabel}
                    </span>
                  </div>
                  <div style={{ fontSize: '13px', color: '#cbd5e1', marginTop: '12px' }}>
                    {t.status === 'Free'
                      ? 'Вільний для посадки'
                      : `${t.itemCount} поз. • ${t.totalAmount} ₴`}
                  </div>
                </div>
              );
            })}
          </div>
        </main>
      ) : (
        /* Order Input & Menu View */
        <div style={{ display: 'flex', flex: 1, overflow: 'hidden' }}>
          {/* Left Area: Categories & Menu Dishes */}
          <section style={{ flex: '1 1 65%', display: 'flex', flexDirection: 'column', borderRight: '1px solid #334155' }}>
            {/* Category tabs */}
            <div style={{
              display: 'flex', gap: '8px', padding: '12px',
              backgroundColor: '#1e293b', borderBottom: '1px solid #334155',
              overflowX: 'auto'
            }}>
              <button
                onClick={handleBackToTables}
                style={{
                  display: 'flex', alignItems: 'center', gap: '4px',
                  backgroundColor: '#334155', color: '#fff', border: 'none',
                  padding: '8px 14px', borderRadius: '8px', fontWeight: '600', cursor: 'pointer'
                }}
              >
                <ChevronLeft size={16} /> Назад до столів
              </button>
              {categories.map((cat) => (
                <button
                  key={cat}
                  onClick={() => setSelectedCategory(cat)}
                  style={{
                    padding: '8px 16px', borderRadius: '8px', fontSize: '14px', fontWeight: '600',
                    border: 'none', cursor: 'pointer',
                    backgroundColor: selectedCategory === cat ? '#38bdf8' : '#334155',
                    color: selectedCategory === cat ? '#0f172a' : '#f8fafc'
                  }}
                >
                  {cat}
                </button>
              ))}
            </div>

            {/* Dishes grid */}
            <div style={{
              flex: 1, padding: '16px', overflowY: 'auto',
              display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(200px, 1fr))',
              gap: '14px'
            }}>
              {menuItems
                .filter((dish) => dish.category === selectedCategory)
                .map((dish) => (
                  <div
                    key={dish.id}
                    onClick={() => {
                      if (dish.modifiers && dish.modifiers.length > 0) {
                        setSelectedDishForModifier(dish);
                      } else {
                        handleAddItem(dish);
                      }
                    }}
                    style={{
                      backgroundColor: '#1e293b',
                      borderRadius: '10px',
                      padding: '14px',
                      border: '1px solid #334155',
                      cursor: 'pointer',
                      display: 'flex',
                      flexDirection: 'column',
                      justifyContent: 'space-between',
                      boxShadow: '0 2px 4px rgba(0,0,0,0.2)'
                    }}
                  >
                    <div>
                      <span style={{ fontSize: '32px' }}>{dish.image}</span>
                      <h4 style={{ fontSize: '15px', fontWeight: '600', margin: '8px 0 4px', color: '#f8fafc' }}>
                        {dish.name}
                      </h4>
                      <span style={{ fontSize: '11px', color: '#38bdf8', textTransform: 'uppercase' }}>
                        Цех: {dish.station}
                      </span>
                    </div>
                    <div style={{
                      display: 'flex', justifyContent: 'space-between', alignItems: 'center',
                      marginTop: '12px', borderTop: '1px solid #334155', paddingTop: '8px'
                    }}>
                      <span style={{ fontSize: '16px', fontWeight: 'bold', color: '#4ade80' }}>
                        {dish.price} ₴
                      </span>
                      <span style={{
                        backgroundColor: '#38bdf8', color: '#0f172a',
                        padding: '4px 10px', borderRadius: '6px', fontSize: '12px', fontWeight: 'bold'
                      }}>
                        + Додати
                      </span>
                    </div>
                  </div>
                ))}
            </div>
          </section>

          {/* Right Area: Order Basket (CRDT OR-Set) */}
          <section style={{ flex: '1 1 35%', display: 'flex', flexDirection: 'column', backgroundColor: '#111827' }}>
            <div style={{
              padding: '14px', backgroundColor: '#1e293b', borderBottom: '1px solid #334155',
              display: 'flex', justifyContent: 'space-between', alignItems: 'center'
            }}>
              <div>
                <h3 style={{ margin: 0, fontSize: '16px', fontWeight: 'bold', color: '#f8fafc' }}>
                  Поточний чек (Стіл #{activeTable})
                </h3>
                <span style={{ fontSize: '11px', color: '#94a3b8' }}>
                  {isCurrentOrderSynced ? `Статус: ${currentOrderStatus}` : 'Нове замовлення (чернетка)'}
                </span>
              </div>
              <span style={{ fontSize: '12px', color: '#94a3b8' }}>
                {visibleItems.length} поз.
              </span>
            </div>

            {/* List of items in CRDT OR-Set */}
            <div style={{ flex: 1, padding: '12px', overflowY: 'auto' }}>
              {visibleItems.length === 0 ? (
                <div style={{ textAlign: 'center', color: '#64748b', marginTop: '40px' }}>
                  <Coffee size={40} style={{ margin: '0 auto 12px' }} />
                  <p>Чек порожній. Оберіть страви з меню зліва.</p>
                </div>
              ) : (
                visibleItems.map((item) => (
                  <div
                    key={item.tag}
                    style={{
                      display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start',
                      padding: '10px', backgroundColor: '#1e293b', borderRadius: '8px',
                      marginBottom: '8px', border: '1px solid #334155'
                    }}
                  >
                    <div style={{ flex: 1 }}>
                      <div style={{ fontWeight: '600', fontSize: '14px', color: '#f8fafc' }}>
                        {item.value.dishName}
                      </div>
                      <div style={{ fontSize: '12px', color: '#4ade80', marginTop: '2px' }}>
                        {item.value.unitPrice} ₴ × {item.value.quantity} = {item.value.unitPrice * item.value.quantity} ₴
                      </div>
                      {item.value.modifiers && item.value.modifiers.length > 0 && (
                        <div style={{ fontSize: '11px', color: '#94a3b8', marginTop: '4px' }}>
                          ⚡ {item.value.modifiers.join(', ')}
                        </div>
                      )}
                      {item.value.note && (
                        <div style={{ fontSize: '11px', color: '#fbbf24', marginTop: '2px' }}>
                          💬 {item.value.note}
                        </div>
                      )}
                      <div style={{ fontSize: '9px', color: '#475569', marginTop: '4px', fontFamily: 'monospace' }}>
                        CRDT Tag: {item.tag.substring(0, 8)}... (Client: {item.clientId.substring(0, 12)})
                      </div>
                    </div>
                    <button
                      onClick={() => handleRemoveItem(item.tag)}
                      style={{
                        background: 'none', border: 'none', color: '#f87171',
                        padding: '6px', cursor: 'pointer'
                      }}
                    >
                      <Trash2 size={16} />
                    </button>
                  </div>
                ))
              )}
            </div>

            {/* Bottom Actions */}
            <div style={{ padding: '16px', backgroundColor: '#1e293b', borderTop: '1px solid #334155' }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: '12px', fontSize: '18px', fontWeight: 'bold', color: '#f8fafc' }}>
                <span>Разом до сплати:</span>
                <span style={{ color: '#4ade80' }}>{currentTotal} ₴</span>
              </div>
              <button
                disabled={visibleItems.length === 0 || isSending}
                onClick={handleSendToKitchen}
                style={{
                  width: '100%', padding: '14px', borderRadius: '8px', border: 'none',
                  backgroundColor: visibleItems.length === 0 || isSending ? '#475569' : '#10b981',
                  color: '#fff', fontSize: '16px', fontWeight: 'bold', cursor: 'pointer',
                  display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '8px'
                }}
              >
                <Send size={18} />
                {isSending
                  ? 'Надсилання...'
                  : isCurrentOrderSynced
                    ? 'Синхронізувати з кухнею (KDS)'
                    : 'Надіслати на кухню (KDS)'}
              </button>
            </div>
          </section>
        </div>
      )}

      {/* Dish Modifier Modal */}
      {selectedDishForModifier && (
        <div style={{
          position: 'fixed', inset: 0, backgroundColor: 'rgba(0,0,0,0.7)',
          display: 'flex', alignItems: 'center', justifyContent: 'center', zIndex: 50
        }}>
          <div style={{
            backgroundColor: '#1e293b', borderRadius: '12px', padding: '24px',
            width: '90%', maxWidth: '450px', border: '1px solid #475569'
          }}>
            <h3 style={{ margin: '0 0 16px', fontSize: '18px', color: '#fff' }}>
              Модифікатори: {selectedDishForModifier.name}
            </h3>

            <div style={{ display: 'flex', flexDirection: 'column', gap: '8px', marginBottom: '16px' }}>
              {selectedDishForModifier.modifiers?.map((mod) => {
                const selected = selectedModifiers.includes(mod);
                return (
                  <button
                    key={mod}
                    onClick={() => {
                      if (selected) {
                        setSelectedModifiers((prev) => prev.filter((m) => m !== mod));
                      } else {
                        setSelectedModifiers((prev) => [...prev, mod]);
                      }
                    }}
                    style={{
                      padding: '10px 14px', borderRadius: '6px', textAlign: 'left',
                      backgroundColor: selected ? '#2563eb' : '#334155',
                      color: '#fff', border: 'none', fontWeight: '500', cursor: 'pointer'
                    }}
                  >
                    {selected ? '✓ ' : '+ '} {mod}
                  </button>
                );
              })}
            </div>

            <input
              type="text"
              placeholder="Коментар для кухаря (опціонально)..."
              value={itemNote}
              onChange={(e) => setItemNote(e.target.value)}
              style={{
                width: '100%', padding: '10px', borderRadius: '6px',
                backgroundColor: '#0f172a', border: '1px solid #475569',
                color: '#fff', marginBottom: '16px', fontSize: '14px', boxSizing: 'border-box'
              }}
            />

            <div style={{ display: 'flex', gap: '10px' }}>
              <button
                onClick={() => {
                  setSelectedDishForModifier(null);
                  setSelectedModifiers([]);
                  setItemNote('');
                }}
                style={{
                  flex: 1, padding: '10px', borderRadius: '6px', border: 'none',
                  backgroundColor: '#475569', color: '#fff', fontWeight: 'bold', cursor: 'pointer'
                }}
              >
                Скасувати
              </button>
              <button
                onClick={() => handleAddItem(selectedDishForModifier, selectedModifiers, itemNote)}
                style={{
                  flex: 1, padding: '10px', borderRadius: '6px', border: 'none',
                  backgroundColor: '#38bdf8', color: '#0f172a', fontWeight: 'bold', cursor: 'pointer'
                }}
              >
                Додати в чек
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
