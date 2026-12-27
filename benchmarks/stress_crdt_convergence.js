import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter, Trend } from 'k6/metrics';

// Custom Metrics for Chapter 4
export const crdtMergeDuration = new Trend('crdt_merge_duration_ms');
export const crdtSuccessfulMerges = new Counter('crdt_successful_merges');

export const options = {
  scenarios: {
    crdt_concurrent_sync: {
      executor: 'ramping-vus',
      startVUs: 5,
      stages: [
        { duration: '10s', target: 15 }, // 15 offline waiter tablets reconnecting
        { duration: '20s', target: 20 }, // 20 concurrent waiters flushing CRDT sync queues
        { duration: '10s', target: 0 },
      ],
      gracefulRampDown: '5s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],              // Error rate under 1%
    http_req_duration: ['p(95)<50', 'p(99)<100'], // NFR target: P99 <= 100ms
    crdt_merge_duration_ms: ['p(95)<50', 'p(99)<100'],
  },
};

const BASE_URL = __ENV.TARGET_URL || 'http://localhost:5002';
const DISH_IDS = [
  'd101-beef-burger',
  'd102-chicken-burger',
  'd201-ribeye-steak',
  'd301-caesar-salad',
  'd401-pizza-margherita',
  'd501-craft-beer-ipa'
];

export default function () {
  const vuId = __VU;
  const iterId = __ITER;
  const orderId = '00000000-0000-0000-0000-' + String(vuId % 10).padStart(12, '0');
  const clientId = `waiter-tablet-${vuId}`;

  // Generate synthetic CRDT OR-Set payload with local offline additions & removals
  const tag1 = `tag-${vuId}-${iterId}-1`;
  const tag2 = `tag-${vuId}-${iterId}-2`;
  const dishChoice = DISH_IDS[(vuId + iterId) % DISH_IDS.length];

  const crdtPayload = {
    clientId: clientId,
    crdtState: {
      addSet: [
        {
          tag: '00000000-0000-0000-0001-' + String(vuId * 1000 + iterId).padStart(12, '0'),
          value: {
            dishId: '00000000-0000-0000-0000-000000000101',
            dishName: dishChoice,
            quantity: 1,
            unitPrice: 240,
            station: 'KitchenHot'
          },
          timestamp: Date.now() - 5000,
          clientId: clientId
        },
        {
          tag: '00000000-0000-0000-0002-' + String(vuId * 1000 + iterId).padStart(12, '0'),
          value: {
            dishId: '00000000-0000-0000-0000-000000000501',
            dishName: 'Craft IPA 0.5L',
            quantity: 2,
            unitPrice: 110,
            station: 'Bar'
          },
          timestamp: Date.now() - 4000,
          clientId: clientId
        }
      ],
      removeSet: [
        // Simulate concurrent removal of a previously observed item
        '00000000-0000-0000-0001-' + String(Math.max(0, vuId * 1000 + iterId - 1)).padStart(12, '0')
      ]
    }
  };

  const startTime = Date.now();
  const res = http.post(
    `${BASE_URL}/api/orders/${orderId}/sync`,
    JSON.stringify(crdtPayload),
    {
      headers: { 'Content-Type': 'application/json' },
      timeout: '5s'
    }
  );

  const duration = Date.now() - startTime;
  crdtMergeDuration.add(duration);

  const success = check(res, {
    'status is 200 (Merge Success)': (r) => r.status === 200,
    'has visible items': (r) => {
      try {
        return r.status === 200 && r.json('visibleItems') !== undefined;
      } catch (e) {
        return false;
      }
    },
  });

  if (success) {
    crdtSuccessfulMerges.add(1);
  }

  sleep(0.1);
}
