# Build stage
FROM node:22-alpine AS build
WORKDIR /app
COPY src/frontend/netjournal-app/package*.json ./
RUN npm install --no-audit --no-fund
COPY src/frontend/netjournal-app/ .
RUN npm run build

# Production serving
FROM nginx:alpine
COPY docker/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist/netjournal-app/browser /usr/share/nginx/html
EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
