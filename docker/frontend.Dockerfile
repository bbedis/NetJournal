# Build stage
FROM node:22-alpine AS build
WORKDIR /app
COPY src/frontend/netjournal-app/package*.json ./
RUN npm install --no-audit --no-fund
COPY src/frontend/netjournal-app/ .
RUN npm run build

# Production serving
FROM nginx:alpine
COPY docker/nginx.conf /etc/nginx/templates/default.conf.template
COPY docker/frontend-entrypoint.sh /usr/local/bin/frontend-entrypoint.sh
COPY --from=build /app/dist/netjournal-app/browser /usr/share/nginx/html
ENTRYPOINT ["/usr/local/bin/frontend-entrypoint.sh"]
CMD ["nginx", "-g", "daemon off;"]
EXPOSE 80
