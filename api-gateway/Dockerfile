# syntax=docker/dockerfile:1.7
FROM nginx:1.30-alpine

RUN apk update \
    && apk upgrade --no-cache \
    && mkdir -p /tmp/nginx \
    && chown -R nginx:nginx /tmp/nginx

# A imagem oficial processa templates antes de iniciar o nginx. O filtro evita
# que variáveis nativas do nginx (como $request_id) sejam substituídas.
ENV NGINX_ENVSUBST_OUTPUT_DIR=/tmp/nginx \
    NGINX_ENVSUBST_FILTER="^(ESTOQUE_UPSTREAM|FATURAMENTO_UPSTREAM|CORS_ALLOWED_ORIGIN|NGINX_RESOLVER|GATEWAY_SERVICE_TOKEN)$" \
    ESTOQUE_UPSTREAM=estoque-service:8080 \
    FATURAMENTO_UPSTREAM=faturamento-service:8080 \
    CORS_ALLOWED_ORIGIN=http://localhost:4200 \
    NGINX_RESOLVER=127.0.0.11:53

COPY nginx.conf /etc/nginx/templates/nginx.conf.template
COPY response_headers.conf /etc/nginx/response_headers.conf
COPY --chmod=755 validate-runtime-secrets.sh /docker-entrypoint.d/05-validate-runtime-secrets.sh

USER nginx
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=3s --start-period=5s --retries=3 \
  CMD wget -q -O /dev/null http://127.0.0.1:8080/health || exit 1

STOPSIGNAL SIGQUIT
CMD ["nginx", "-c", "/tmp/nginx/nginx.conf", "-g", "daemon off;"]
