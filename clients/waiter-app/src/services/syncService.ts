import { db } from '../db/waiterDb';
import { generateUuid, ORSet, ORSetElement, ORSetState } from '../crdt/ORSet';
import { OrderItem, OrderSummaryDto } from '../types';

export const CLIENT_ID = (() => {
  const stored = localStorage.getItem('horeca_waiter_client_id');
  if (stored) return stored;
  const newId = 'waiter-tab-' + generateUuid().slice(0, 8);
  localStorage.setItem('horeca_waiter_client_id', newId);
  return newId;
})();

/**
 * Reconciles local CRDT OR-Set state with the authoritative post-merge visible items
 * returned by the server, preserving tombstones for items removed on other tablets.
 */
function reconcileWithServerVisible(
  localState: ORSetState<OrderItem>,
  serverVisible: ORSetElement<OrderItem>[]
): ORSetState<OrderItem> {
  const serverVisibleTags = new Set(serverVisible.map((e) => e.tag));
  const merged = new ORSet<OrderItem>(localState);

  for (const elem of localState.addSet) {
    if (!serverVisibleTags.has(elem.tag)) {
      merged.remove(elem.tag);
    }
  }

  merged.applyState({ addSet: serverVisible, removeSet: [] });
  return merged.getState();
}

export async function syncOrderDirectly(
  orderId: string,
  crdtState: ORSetState<OrderItem>,
  tableNumber: number,
  waiterId: string,
  clientId: string = CLIENT_ID
): Promise<OrderSummaryDto | null> {
  const response = await fetch(`/api/orders/${orderId}/sync`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      clientId,
      crdtState,
      tableNumber,
      waiterId
    })
  });

  if (!response.ok) {
    return null;
  }

  const dto: OrderSummaryDto = await response.json();

  // If server merged an offline table draft into an existing active order, drop the temporary ID
  if (dto.orderId !== orderId) {
    await db.orders.delete(orderId);
  }

  const existing = await db.orders.get(dto.orderId);
  const baseState = existing?.crdtState ?? crdtState;
  const reconciledState = reconcileWithServerVisible(baseState, dto.visibleItems);

  await db.orders.put({
    orderId: dto.orderId,
    tableNumber: dto.tableNumber,
    waiterId: dto.waiterId,
    status: dto.status,
    crdtState: reconciledState,
    totalAmount: dto.totalAmount,
    synced: true,
    updatedAt: Date.now()
  });

  return dto;
}

export async function queueOrderSync(
  orderId: string,
  crdtState: ORSetState<OrderItem>,
  tableNumber: number,
  waiterId: string,
  effectiveOnline: boolean,
  clientId: string = CLIENT_ID
): Promise<void> {
  await db.syncQueue.add({
    orderId,
    tableNumber,
    waiterId,
    clientId,
    crdtState,
    createdAt: Date.now()
  });

  if (effectiveOnline) {
    await flushSyncQueue(effectiveOnline);
  }
}

export interface FlushSyncResult {
  synced: number;
  failed: number;
  remappedOrderIds: Record<string, string>;
}

export async function flushSyncQueue(effectiveOnline: boolean = true): Promise<FlushSyncResult> {
  if (!navigator.onLine || !effectiveOnline) {
    return { synced: 0, failed: 0, remappedOrderIds: {} };
  }

  const queue = await db.syncQueue.orderBy('id').toArray();
  let synced = 0;
  let failed = 0;
  const remappedOrderIds: Record<string, string> = {};

  for (const item of queue) {
    const targetOrderId = remappedOrderIds[item.orderId] ?? item.orderId;

    try {
      const response = await fetch(`/api/orders/${targetOrderId}/sync`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({
          clientId: item.clientId,
          crdtState: item.crdtState,
          tableNumber: item.tableNumber,
          waiterId: item.waiterId
        })
      });

      if (response.ok) {
        const dto: OrderSummaryDto = await response.json();
        if (item.id !== undefined) {
          await db.syncQueue.delete(item.id);
        }

        // If server merged this offline order into an existing active order for the same table
        if (dto.orderId !== targetOrderId) {
          remappedOrderIds[item.orderId] = dto.orderId;
          remappedOrderIds[targetOrderId] = dto.orderId;
          await db.orders.delete(targetOrderId);
          await db.syncQueue
            .where('orderId')
            .equals(targetOrderId)
            .modify({ orderId: dto.orderId });
        }

        const existing = await db.orders.get(dto.orderId);
        const remainingForOrder = await db.syncQueue.where('orderId').equals(dto.orderId).count();

        if (remainingForOrder === 0) {
          const baseState = existing?.crdtState ?? item.crdtState;
          const reconciledState = reconcileWithServerVisible(baseState, dto.visibleItems);

          await db.orders.put({
            orderId: dto.orderId,
            tableNumber: dto.tableNumber,
            waiterId: dto.waiterId,
            status: dto.status,
            crdtState: reconciledState,
            totalAmount: dto.totalAmount,
            synced: true,
            updatedAt: Date.now()
          });
        }
        synced++;
      } else {
        failed++;
      }
    } catch (err) {
      console.warn('Sync attempt failed (network error):', err);
      failed++;
      break;
    }
  }

  return { synced, failed, remappedOrderIds };
}
