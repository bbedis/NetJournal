import 'zone.js';
console.log("Executing test.ts");
import { vi, expect as vitestExpect } from 'vitest';
Object.assign(globalThis, { jest: vi });
if (typeof (globalThis as any).global !== 'undefined') Object.assign((globalThis as any).global, { jest: vi });
if (typeof window !== 'undefined') Object.assign(window, { jest: vi });
import 'zone.js/testing';

// Jasmine polyfills for Vitest
const spyOnPolyfill = (obj: any, method: string) => {
  const spy = vi.spyOn(obj, method as any);
  const spyWithJasmineApi = Object.assign(spy, {
    and: {
      returnValue: (val: any) => {
        spy.mockReturnValue(val);
        return spyWithJasmineApi;
      },
      callThrough: () => {
        return spyWithJasmineApi;
      },
      stub: () => {
        spy.mockImplementation(() => {});
        return spyWithJasmineApi;
      }
    }
  });
  return spyWithJasmineApi;
};

const jasminePolyfill = {
  objectContaining: (val: any) => vitestExpect.objectContaining(val),
  any: (val: any) => vitestExpect.any(val),
};

// Assign to all possible global contexts
Object.assign(globalThis, { spyOn: spyOnPolyfill, jasmine: jasminePolyfill, jest: vi });
if (typeof (globalThis as any).global !== 'undefined') {
  Object.assign((globalThis as any).global, { spyOn: spyOnPolyfill, jasmine: jasminePolyfill, jest: vi });
}
if (typeof window !== 'undefined') {
  Object.assign(window, { spyOn: spyOnPolyfill, jasmine: jasminePolyfill, jest: vi });
}

import { TestBed } from '@angular/core/testing';
import {
  BrowserDynamicTestingModule,
  platformBrowserDynamicTesting,
} from '@angular/platform-browser-dynamic/testing';
import { signal, Output as OutputCtor, EventEmitter } from '@angular/core';

import { getTestBed } from '@angular/core/testing';

const testBed = getTestBed();
if (!testBed.platform) {
  testBed.initTestEnvironment(
    BrowserDynamicTestingModule,
    platformBrowserDynamicTesting(),
    {
      teardown: { destroyAfterEach: true },
    }
  );
}

// Polyfill signal-based input()/output() for tests where components
// are not compiled by the Angular AoT compiler.
function createInputSignal<T>(defaultValue: T): () => T {
  const _s = signal(defaultValue);
  const fn = _s.asReadonly.bind(_s);
  (fn as any).asReadonly = () => _s.asReadonly();
  return fn as unknown as () => T;
}

function input<T>(defaultValue?: T, config?: string | { transform?: (v: any) => T }): () => T {
  return createInputSignal(defaultValue as T);
}

input.required = function required<T>(): () => T {
  return createInputSignal(undefined as unknown as T);
};

Object.assign(globalThis, {
  input,
  output: function output<T>(): EventEmitter<T> {
    return new EventEmitter();
  },
  Output: OutputCtor,
});
