export interface ORSetElement<T> {
  tag: string;
  value: T;
  timestamp: number;
  clientId: string;
}

export interface ORSetState<T> {
  addSet: ORSetElement<T>[];
  removeSet: string[];
}

export function generateUuid(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = (Math.random() * 16) | 0;
    const v = c === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

/**
 * Observed-Remove Set (OR-Set) CRDT implementation in TypeScript.
 * Matches backend HoReCa.CrdtCore.ORSet for seamless distributed offline synchronization.
 */
export class ORSet<T> {
  private addSet: Map<string, ORSetElement<T>> = new Map();
  private removeSet: Set<string> = new Set();

  constructor(initialState?: ORSetState<T>) {
    if (initialState) {
      this.applyState(initialState);
    }
  }

  public add(value: T, clientId: string, customTag?: string, customTimestamp?: number): string {
    const tag = customTag || generateUuid();
    const timestamp = customTimestamp || Date.now();
    const element: ORSetElement<T> = { tag, value, timestamp, clientId };
    this.addSet.set(tag, element);
    return tag;
  }

  public remove(tag: string): boolean {
    if (this.addSet.has(tag)) {
      this.removeSet.add(tag);
      return true;
    }
    return false;
  }

  public containsTag(tag: string): boolean {
    return this.addSet.has(tag) && !this.removeSet.has(tag);
  }

  public getVisibleElements(): ORSetElement<T>[] {
    const visible: ORSetElement<T>[] = [];
    for (const [tag, element] of this.addSet.entries()) {
      if (!this.removeSet.has(tag)) {
        visible.push(element);
      }
    }
    return visible;
  }

  public getVisibleValues(): T[] {
    return this.getVisibleElements().map((e) => e.value);
  }

  public getState(): ORSetState<T> {
    return {
      addSet: Array.from(this.addSet.values()),
      removeSet: Array.from(this.removeSet.values())
    };
  }

  public applyState(state: ORSetState<T>): void {
    for (const elem of state.addSet) {
      if (!this.addSet.has(elem.tag)) {
        this.addSet.set(elem.tag, elem);
      }
    }
    for (const tag of state.removeSet) {
      this.removeSet.add(tag);
    }
  }

  public merge(other: ORSet<T> | ORSetState<T>): void {
    const state = other instanceof ORSet ? other.getState() : other;
    this.applyState(state);
  }

  public clone(): ORSet<T> {
    return new ORSet<T>(this.getState());
  }
}
