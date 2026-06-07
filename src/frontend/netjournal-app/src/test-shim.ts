// Test shim — re-exports Angular core with polyfilled signal-based input()/output()
// Used by Vite alias to replace @angular/core in tests.
import { signal, EventEmitter } from '@angular/core';

function createInputSignal<T>(defaultValue: T): () => T {
  const _s = signal(defaultValue);
  const fn = _s.asReadonly.bind(_s);
  (fn as any).asReadonly = () => _s.asReadonly();
  return fn as unknown as () => T;
}

const _inputPolyfill = <T>(defaultValue?: T, _config?: string | { transform?: (v: any) => T }): () => T => {
  return createInputSignal(defaultValue as T);
};
_inputPolyfill.required = <T>(): () => T => {
  return createInputSignal(undefined as unknown as T);
};

const _outputPolyfill = <T>(): EventEmitter<T> => {
  return new EventEmitter();
};

// Re-export everything from Angular core
export * from '@angular/core';

// Override with polyfilled versions
export {
  _inputPolyfill as input,
  _outputPolyfill as output,
};
