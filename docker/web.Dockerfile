FROM node:22-alpine AS build
WORKDIR /source
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web .
# off wycofuje service worker z przeglądarek.
ARG SERVICE_WORKER=on
RUN SERVICE_WORKER="$SERVICE_WORKER" npm run build

FROM nginxinc/nginx-unprivileged:stable-alpine
COPY docker/nginx.conf.template /etc/nginx/templates/default.conf.template
RUN rm /etc/nginx/conf.d/default.conf
COPY --from=build /source/dist /usr/share/nginx/html
