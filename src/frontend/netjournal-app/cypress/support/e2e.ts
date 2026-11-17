// Cypress E2E support file.
// Pull in the global `cy`, `describe`, `it`, `beforeEach`, etc. type
// declarations via a triple-slash reference instead of `import 'cypress'`.
// A runtime `import 'cypress'` makes the webpack-preprocessor bundle the
// cypress package entry for the browser, which pulls node core modules
// (node:os / node:process / node:string_decoder) that webpack 5 cannot
// polyfill — an UnhandledSchemeError on every spec. The type reference gives
// the same globals without emitting a runtime import.
/// <reference types="cypress" />
