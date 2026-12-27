import Dexie, { type EntityTable } from 'dexie';
import { OrderRecord, SyncQueueItem, Dish } from '../types';

const UUID_REGEX = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function isValidUuid(value?: string | null): boolean {
  return !!value && UUID_REGEX.test(value);
}

export class WaiterDatabase extends Dexie {
  orders!: EntityTable<OrderRecord, 'orderId'>;
  syncQueue!: EntityTable<SyncQueueItem, 'id'>;
  menu!: EntityTable<Dish, 'id'>;

  constructor() {
    super('HoReCaWaiterDb');
    this.version(1).stores({
      orders: 'orderId, tableNumber, status, synced, updatedAt',
      syncQueue: '++id, orderId, createdAt',
      menu: 'id, category, station'
    });
  }
}

export const db = new WaiterDatabase();

// Menu dataset with valid backend UUIDs
export const INITIAL_MENU: Dish[] = [
  {
    id: '00000000-0000-0000-0000-000000000101',
    name: 'Крафтовий Бургер з Яловичиною',
    price: 240,
    category: 'Бургери',
    station: 'KitchenHot',
    image: '🍔',
    modifiers: ['Medium Rare', 'Medium', 'Well Done', 'Подвійний сир (+40 грн)', 'Бекон (+35 грн)']
  },
  {
    id: '00000000-0000-0000-0000-000000000102',
    name: 'Кріспі Чікен Бургер',
    price: 210,
    category: 'Бургери',
    station: 'KitchenHot',
    image: '🍔',
    modifiers: ['Гострий халапеньйо', 'Без цибулі', 'Додатковий соус (+25 грн)']
  },
  {
    id: '00000000-0000-0000-0000-000000000201',
    name: 'Стейк Рібай (Dry Aged)',
    price: 520,
    category: 'Мʼясо & Гриль',
    station: 'KitchenHot',
    image: '🥩',
    modifiers: ['Rare', 'Medium Rare', 'Medium', 'Соус Демігляс', 'Соус Перцевий']
  },
  {
    id: '00000000-0000-0000-0000-000000000301',
    name: 'Салат Цезар з Куркою гриль',
    price: 195,
    category: 'Салати',
    station: 'KitchenCold',
    image: '🥗',
    modifiers: ['Без крутонів', 'Соус окремо', 'Додатковий пармезан']
  },
  {
    id: '00000000-0000-0000-0000-000000000302',
    name: 'Салат з Буратою та Томатами',
    price: 260,
    category: 'Салати',
    station: 'KitchenCold',
    image: '🍅',
    modifiers: ['Песто з базиліку', 'Бальзамічний крем']
  },
  {
    id: '00000000-0000-0000-0000-000000000401',
    name: 'Піца Маргарита D.O.P.',
    price: 220,
    category: 'Піца',
    station: 'Pizza',
    image: '🍕',
    modifiers: ['Тонке тісто', 'Бортик з сиром Філадельфія (+60 грн)']
  },
  {
    id: '00000000-0000-0000-0000-000000000402',
    name: 'Піца 4 Сири з Трюфельним медом',
    price: 290,
    category: 'Піца',
    station: 'Pizza',
    image: '🧀',
    modifiers: ['Додати горіхи', 'Гостра олія']
  },
  {
    id: '00000000-0000-0000-0000-000000000501',
    name: 'Крафтове Пиво IPA 0.5L',
    price: 110,
    category: 'Бар',
    station: 'Bar',
    image: '🍺'
  },
  {
    id: '00000000-0000-0000-0000-000000000502',
    name: 'Коктейль Aperol Spritz',
    price: 185,
    category: 'Бар',
    station: 'Bar',
    image: '🍹'
  },
  {
    id: '00000000-0000-0000-0000-000000000503',
    name: 'Лимонад Ягідний 0.4L',
    price: 85,
    category: 'Бар',
    station: 'Bar',
    image: '🥤'
  }
];

let initPromise: Promise<void> | null = null;

export function initLocalMenu(): Promise<void> {
  if (!initPromise) {
    initPromise = (async () => {
      // Refresh menu atomically inside a transaction so StrictMode double-mount never races clear/add
      await db.transaction('rw', db.menu, async () => {
        await db.menu.clear();
        await db.menu.bulkPut(INITIAL_MENU);
      });

      // Clean up any legacy non-UUID orders or sync items created prior to backend UUID alignment
      try {
        const allOrders = await db.orders.toArray();
        const invalidOrderIds = allOrders
          .filter(
            (o) =>
              !isValidUuid(o.orderId) ||
              (o.crdtState?.addSet ?? []).some(
                (el) => !isValidUuid(el?.tag) || !isValidUuid(el?.value?.dishId)
              )
          )
          .map((o) => o.orderId);

        if (invalidOrderIds.length > 0) {
          await db.orders.bulkDelete(invalidOrderIds);
        }

        const allQueue = await db.syncQueue.toArray();
        const invalidQueueIds = allQueue
          .filter(
            (q) =>
              !isValidUuid(q.orderId) ||
              (q.crdtState?.addSet ?? []).some(
                (el) => !isValidUuid(el?.tag) || !isValidUuid(el?.value?.dishId)
              )
          )
          .map((q) => q.id!)
          .filter((id) => id !== undefined);

        if (invalidQueueIds.length > 0) {
          await db.syncQueue.bulkDelete(invalidQueueIds);
        }
      } catch (err) {
        console.warn('Legacy IndexedDB cleanup skipped:', err);
      }
    })();
  }
  return initPromise;
}
