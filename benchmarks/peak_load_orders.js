import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend, Counter } from 'k6/metrics';

// Percentiles tracking for dissertation Chapter 4
export const orderLatency = new Trend('order_creation_latency_ms');
export const ordersPlacedTotal = new Counter('orders_placed_total');

export const options = {
  scenarios: {
    restaurant_lunch_rush: {
      executor: 'ramping-arrival-rate',
      startRate: 10,
      timeUnit: '1s',
      preAllocatedVUs: 10,
      maxVUs: 25,
      stages: [
        { duration: '10s', target: 20 }, // Baseline load: 20 RPS (~1,200 orders/min)
        { duration: '20s', target: 40 }, // Peak Restaurant Rush on 1 vCPU: 40 RPS (~2,400 orders/min)
        { duration: '10s', target: 10 }, // Ramp-down
      ],
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],              // Error rate under 1%
    http_req_duration: ['p(95)<50', 'p(99)<100'], // ISO/IEC 25010 NFR target: P99 <= 100ms
    order_creation_latency_ms: ['p(95)<50', 'p(99)<100'],
  },
};

const BASE_URL = __ENV.TARGET_URL || 'http://localhost:5002';

export default function () {
  const table = Math.floor(1 + Math.random() * 25);
  const waiterId = `waiter-${Math.floor(1 + Math.random() * 8)}`;
  const clientId = `tab-pos-${__VU}`;

  const payload = {
    tableNumber: table,
    waiterId: waiterId,
    clientId: clientId,
    initialItems: [
      {
        dishId: '00000000-0000-0000-0000-000000000101',
        dishName: 'Craft Beef Burger',
        quantity: 2,
        unitPrice: 240,
        station: 'KitchenHot'
      },
      {
        dishId: '00000000-0000-0000-0000-000000000501',
        dishName: 'Craft Beer IPA',
        quantity: 2,
        unitPrice: 110,
        station: 'Bar'
      }
    ]
  };

  const startTime = Date.now();
  const res = http.post(
    `${BASE_URL}/api/orders`,
    JSON.stringify(payload),
    {
      headers: { 'Content-Type': 'application/json' },
      timeout: '5s'
    }
  );

  const duration = Date.now() - startTime;
  orderLatency.add(duration);

  const success = check(res, {
    'created status 201': (r) => r.status === 201,
    'has valid order id': (r) => {
      try {
        return r.status === 201 && r.json('orderId') !== undefined;
      } catch (e) {
        return false;
      }
    },
  });

  if (success) {
    ordersPlacedTotal.add(1);
  }
}
