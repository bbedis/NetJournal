export const environment = {
  production: false,
  // 5005, not the usual 5000: macOS AirPlay Receiver holds host :5000. Mirrors docker-compose.dev.yml.
  apiBaseUrl: 'http://localhost:5005'
};
