export const environment = {
  production: true,
  apiBaseUrl: '',
  // Same-origin in dev-of-record: the gateway is expected to route /api/market/* to the
  // Market API like it does /api/articles. NOT verified against a real deployment — if the
  // Markets page 404s in prod, the gateway rule is missing, not the frontend.
  marketApiBaseUrl: ''
};