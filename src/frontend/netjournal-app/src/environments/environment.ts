export const environment = {
  production: false,
  // 5005, not the usual 5000: macOS AirPlay Receiver holds host :5000. Mirrors docker-compose.dev.yml.
  apiBaseUrl: 'http://localhost:5005',
  // The Market API runs as its own container on 5001 (docker-compose.dev.yml) and its CORS
  // allow-list already names http://localhost:4200.
  marketApiBaseUrl: 'http://localhost:5001'
};
