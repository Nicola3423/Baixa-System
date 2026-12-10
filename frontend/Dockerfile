# syntax=docker/dockerfile:1.7
FROM node:20.19-alpine AS dependencies
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund

# Execute com: docker build --target dev -t korpo-frontend:dev .
# Monte o código em /app para refletir alterações sem reconstruir a imagem.
FROM dependencies AS dev
ENV NODE_ENV=development
COPY . .
EXPOSE 8080
CMD ["npm", "start", "--", "--host", "0.0.0.0", "--port", "8080", "--poll", "1000"]

FROM dependencies AS build
ARG ANGULAR_CONFIGURATION=production
COPY . .
RUN npm run build -- --configuration "${ANGULAR_CONFIGURATION}"

FROM nginx:1.30-alpine AS production
RUN apk update && apk upgrade --no-cache
COPY nginx.conf /etc/nginx/nginx.conf
COPY --from=build --chown=nginx:nginx /app/dist/frontend/browser/ /usr/share/nginx/html/
USER nginx
EXPOSE 8080
STOPSIGNAL SIGQUIT
CMD ["nginx", "-g", "daemon off;"]
