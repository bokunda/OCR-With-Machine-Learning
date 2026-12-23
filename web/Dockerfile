FROM node:24-alpine AS build
WORKDIR /app

COPY package.json package-lock.json ./
RUN npm ci

COPY . .
# Files from public/ keep the permissions of the checkout, and nginx has to read them whatever those are.
RUN npm run build && chmod -R a+rX dist

FROM nginx:1.27-alpine AS runtime
COPY nginx.conf /etc/nginx/templates/default.conf.template
# The address passed on for per-visitor limits. By default a header sent by the visitor is ignored; behind a trusted
# proxy, set this to $http_x_forwarded_for.
ENV VISITOR_ADDRESS='$remote_addr' NGINX_ENVSUBST_FILTER='^VISITOR_ADDRESS$'
COPY --from=build /app/dist /usr/share/nginx/html

EXPOSE 80

CMD ["nginx", "-g", "daemon off;"]
