import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter, Trend } from 'k6/metrics';

export const sagaDuration = new Trend('saga_execution_duration_ms');
export const compensationDuration = new Trend('compensation_duration_ms');
export const successfulCheckouts = new Counter('saga_successful_checkouts');
export const compensatedRefunds = new Counter('saga_compensated_refunds');

export const options = {
  scenarios: {
    saga_chaos_stress: {
      executor: 'constant-vus',
      vus: 20,
      duration: '45s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'], // 422 UnprocessableEntity for Compensated is expected & handled
    saga_execution_duration_ms: ['p(95)<300', 'p(99)<500'],
    compensation_duration_ms: ['p(95)<250'],
  },
};

const FISCAL_URL = __ENV.FISCAL_URL || 'http://localhost:5003';

export function setup() {
  // Configure simulator to inject 10% random PRRO failures for resilience testing
  http.post(
    `${FISCAL_URL}/api/fiscal/configure-simulator`,
    JSON.stringify({
      simulateFailure: false,
      failureRatePercent: 10.0,
      simulateTimeout: false
    }),
    { headers: { 'Content-Type': 'application/json' } }
  );
  console.log('Configured PRRO Simulator with 10% failure rate injection for Saga testing.');
}

export default function () {
  const vuId = __VU;
  const iterId = __ITER;
  const orderId = '00000000-0000-0000-0000-' + String(vuId * 1000 + iterId).padStart(12, '0');

  const checkoutPayload = {
    sagaId: '00000000-0000-0000-0001-' + String(vuId * 1000 + iterId).padStart(12, '0'),
    orderId: orderId,
    amount: 450.00,
    paymentMethod: 'CreditCard',
    cashierId: `cashier-${vuId % 3}`,
    items: [
      {
        dishId: '00000000-0000-0000-0000-000000000101',
        name: 'Craft Burger',
        quantity: 1,
        unitPrice: 240.00,
        vatRate: 0.20
      },
      {
        dishId: '00000000-0000-0000-0000-000000000102',
        name: 'Crispy Chicken Burger',
        quantity: 1,
        unitPrice: 210.00,
        vatRate: 0.20
      }
    ]
  };

  const startTime = Date.now();
  const res = http.post(
    `${FISCAL_URL}/api/fiscal/checkout`,
    JSON.stringify(checkoutPayload),
    {
      headers: { 'Content-Type': 'application/json' },
      responseCallback: http.expectedStatuses(200, 422),
      timeout: '6s'
    }
  );

  const duration = Date.now() - startTime;
  sagaDuration.add(duration);

  if (res.status === 200) {
    try {
      const json = res.json();
      check(res, {
        'saga completed': () => json && json.status === 'Completed',
        'has fiscal receipt number': () => json && json.fiscalReceiptNumber !== null,
      });
      successfulCheckouts.add(1);
    } catch (e) {}
  } else if (res.status === 422) {
    // 422 indicates PRRO failure caused compensating refund transaction
    try {
      const json = res.json();
      check(res, {
        'saga compensated': () => json && json.status === 'Compensated',
        'refund executed': () => json && json.compensationDetails !== null,
      });
      compensatedRefunds.add(1);
      compensationDuration.add(duration);
    } catch (e) {}
  }

  sleep(0.2);
}
