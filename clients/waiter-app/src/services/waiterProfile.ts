import { generateUuid } from '../crdt/ORSet';

export interface WaiterProfile {
  id: 'waiter-1' | 'waiter-2';
  name: string;
  cardNumber: number;
  shortLabel: string;
  accentColor: string;
}

export const WAITER_PROFILES: WaiterProfile[] = [
  {
    id: 'waiter-1',
    name: 'Олександр К.',
    cardNumber: 4,
    shortLabel: 'Офіціант 1 (Олександр)',
    accentColor: '#0284c7'
  },
  {
    id: 'waiter-2',
    name: 'Марія П.',
    cardNumber: 7,
    shortLabel: 'Офіціант 2 (Марія)',
    accentColor: '#7c3aed'
  }
];

const PROFILE_STORAGE_KEY = 'horeca_waiter_profile_id';

export function getInitialWaiterProfile(): WaiterProfile {
  if (typeof window !== 'undefined') {
    const params = new URLSearchParams(window.location.search);
    const paramWaiter = params.get('waiter');
    if (paramWaiter === '2' || paramWaiter === 'waiter-2') {
      localStorage.setItem(PROFILE_STORAGE_KEY, 'waiter-2');
      return WAITER_PROFILES[1];
    }
    if (paramWaiter === '1' || paramWaiter === 'waiter-1') {
      localStorage.setItem(PROFILE_STORAGE_KEY, 'waiter-1');
      return WAITER_PROFILES[0];
    }

    const stored = localStorage.getItem(PROFILE_STORAGE_KEY);
    const match = WAITER_PROFILES.find((p) => p.id === stored);
    if (match) return match;
  }

  return WAITER_PROFILES[0];
}

export function saveWaiterProfile(profileId: WaiterProfile['id']): void {
  localStorage.setItem(PROFILE_STORAGE_KEY, profileId);
}

export function getClientIdForProfile(profileId: WaiterProfile['id']): string {
  const key = `horeca_waiter_client_id_${profileId}`;
  const stored = localStorage.getItem(key);
  if (stored) return stored;

  const newId = `${profileId}-${generateUuid().slice(0, 8)}`;
  localStorage.setItem(key, newId);
  return newId;
}
