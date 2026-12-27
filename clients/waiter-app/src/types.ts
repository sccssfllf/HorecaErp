import { ORSetElement, ORSetState } from './crdt/ORSet';

export interface OrderItem {
  dishId: string;
  dishName: string;
  quantity: number;
  unitPrice: number;
  station: 'KitchenHot' | 'KitchenCold' | 'Bar' | 'Pizza';
  note?: string;
  modifiers?: string[];
}

export type OrderStatus = 'Created' | 'InCooking' | 'Ready' | 'Served' | 'Paid' | 'Cancelled';

export interface OrderRecord {
  orderId: string;
  tableNumber: number;
  waiterId: string;
  status: OrderStatus;
  crdtState: ORSetState<OrderItem>;
  totalAmount: number;
  synced: boolean;
  updatedAt: number;
}

export interface SyncQueueItem {
  id?: number;
  orderId: string;
  tableNumber: number;
  waiterId: string;
  clientId: string;
  crdtState: ORSetState<OrderItem>;
  createdAt: number;
}

export interface OrderSummaryDto {
  orderId: string;
  tableNumber: number;
  waiterId: string;
  status: OrderStatus;
  totalAmount: number;
  paidAmount: number;
  visibleItems: ORSetElement<OrderItem>[];
  createdAt: string;
  updatedAt: string;
}

export interface Dish {
  id: string;
  name: string;
  price: number;
  category: string;
  station: 'KitchenHot' | 'KitchenCold' | 'Bar' | 'Pizza';
  image: string;
  modifiers?: string[];
}
