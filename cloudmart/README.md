# CloudMart — Microservices Production Lab

Lab microservice tự chứa trong thư mục `cloudmart/`, dùng để thực hành:

- Thiết kế microservice với API Gateway, database-per-service, MongoDB.
- Distributed tracing, metrics, logs và dashboards.
- Query optimization bằng `explain()`: text index so với regex/COLLSCAN.
- Chaos engineering: latency, lỗi 5xx, fail-next, flaky.
- Production incident drills: saga compensation, outbox, RabbitMQ outage, rate limit.
- Load test bằng k6 và smoke test end-to-end.
- Cloudflare Tunnel / Access / Pages / WAF / Cache Rules ở mức free tier.

> Đây là môi trường lab. Không dùng cấu hình trong repo này cho production thật khi chưa thay toàn bộ secret, bật TLS và giới hạn network.

---

## 1. Kiến trúc

```text
                         +--------------------------------------+
                         |  Angular 21 SPA  (web / nginx :80)   |
                         +------------------+-------------------+
                                            | /api
                                            v
                         +--------------------------------------+
                         |  API Gateway :8080 (YARP)            |
                         |  JWT · rate limit · CORS · trace id  |
                         +--+--------+---------+---------+------+
                            |        |         |         |
                   +--------v--+ +---v-----+ +-v-------+ +v-------------+
                   | Identity  | | Catalog | | Orders  | | Notifications|
                   | identitydb| | catalogdb| | ordersdb| | notificationsdb
                   +-----------+ +---------+ +----+----+ +------+-------+
                                               |  |             ^
                            internal stock <---+  |             | order.created
                            internal payment <----+             |
                                               |             |
                                               +--> Outbox --> RabbitMQ
                                                          (transactional outbox)

  Mọi service --OTLP--> OTel Collector --gRPC--> Tempo (traces)
                     \--OTLP HTTP--> Loki (logs)
  Prometheus <-- scrape :8889 -- OTel Collector <-- MongoDB / RabbitMQ receivers
  Grafana --> Prometheus + Loki + Tempo
```

Điểm quan trọng:

- **Database-per-service**: `identitydb`, `catalogdb`, `ordersdb`, `paymentsdb`, `notificationsdb` trên cùng một MongoDB instance của lab. Không service nào đọc trực tiếp DB của service khác.
- **Orders** gọi nội bộ Catalog để giữ stock và Payments để authorize. Nếu một bước fail, saga sẽ release stock/void payment.
- **Transactional outbox**: Order và outbox event được ghi trong cùng một Mongo document/transaction logic; dispatcher publish `order.created` sang RabbitMQ. Notifications consume idempotently bằng `eventId` unique.
- **Gateway** là điểm vào duy nhất của API. Payments và các endpoint `/internal/*` không được expose qua gateway.
- **Cloudflare** chỉ là lớp edge tùy chọn. Lab chạy đầy đủ khi không có tài khoản Cloudflare.

---

## 2. Thành phần

| Thành phần | Vai trò | Cổng host |
|---|---|---|
| `web` | Angular SPA + nginx, proxy `/api` sang gateway | `8088` |
| `gateway` | YARP, JWT, rate limit, CORS, security headers, correlation id | `8080` |
| `identity` | Đăng ký, đăng nhập, JWT, seed tài khoản | nội bộ |
| `catalog` | 20.000 sản phẩm, search, query explain, reserve/release stock | nội bộ |
| `orders` | Tạo đơn, idempotency, saga, outbox | nội bộ |
| `payments` | Authorize/void payment idempotent | nội bộ |
| `notifications` | Consumer RabbitMQ, inbox thông báo | nội bộ |
| `mongo` | MongoDB 8 | `27018` |
| `rabbitmq` | RabbitMQ 4 + management UI | `5673`, `15672` |
| `prometheus` | Metrics, recording rules, alerts | `9095` |
| `grafana` | 4 dashboard đã provision | `3010` |
| `loki` | Log store | `3105` |
| `tempo` | Trace store | `3205` |
| `alertmanager` | Alert routing | `9096` |
| `otel-collector` | OTLP gateway + Mongo/RabbitMQ receivers | `4317`, `4318` |
| `blackbox` | Synthetic probes cho SLO | nội bộ |
| `mongo-express` | DB UI, profile `tools` | `8089` |
| `cloudflared` | Tunnel connector, profile `cloudflare` | — |
| `load-test` | k6 runner, profile `load` | — |

Tất cả cổng host được bind vào `127.0.0.1`. Chỉ web/gateway nên được đưa ra Internet qua Cloudflare Tunnel.

---

## 3. Yêu cầu

- Docker Desktop có Compose v2 và BuildKit.
- Khuyến nghị **6 GB RAM** trống cho Docker (2 GB tối thiểu có thể build rất chậm hoặc OOM).
- Windows PowerShell 5.1+ hoặc PowerShell 7.
- Tùy chọn: k6 để chạy load test ngoài Docker.

Lần build đầu khá lâu vì phải restore/publish .NET 10 và build Angular. Trên máy 2 CPU/4 GB nên build tuần tự:

```powershell
$env:COMPOSE_PARALLEL_LIMIT=1
docker compose build
```

---

## 4. Khởi động nhanh

```powershell
cd cloudmart

# Tạo file secret local (chỉ làm một lần)
if (-not (Test-Path .env)) { Copy-Item .env.example .env }

# Mở .env và đổi JWT_KEY, MONGO_PASSWORD, RABBITMQ_PASSWORD, GRAFANA_ADMIN_PASSWORD
notepad .env

# Build + start toàn bộ lab
docker compose up -d --build

# Theo dõi trạng thái
docker compose ps
```

Nếu đã build xong:

```powershell
docker compose up -d
```

Chờ đến khi tất cả service `healthy`:

```powershell
docker compose ps
Invoke-RestMethod http://localhost:8080/health/ready
```

Mở **<http://localhost:8088>**.

> Lần khởi động đầu, Catalog seed 20.000 sản phẩm và tạo text index. Có thể mất 1–3 phút tùy máy. Trong thời gian đó catalog có thể trả 0 sản phẩm hoặc health `starting`.

### Dừng và reset

```powershell
# Dừng, giữ dữ liệu
docker compose down

# Dừng và xóa toàn bộ volume (Mongo, RabbitMQ, Grafana, Prometheus, Tempo, Loki)
docker compose down -v

# Xem log một service
docker compose logs -f orders
```

---

## 5. Tài khoản và URL

### Tài khoản ứng dụng

| Vai trò | Email | Mật khẩu mặc định |
|---|---|---|
| Admin | `admin@cloudmart.local` | `Admin123!` |
| Customer | `customer@cloudmart.local` | `Customer123!` |

Có thể override bằng `SEED_ADMIN_PASSWORD` / `SEED_CUSTOMER_PASSWORD` trong `.env` **trước lần seed đầu tiên**. Nếu DB đã có user, đổi biến không tự đổi password cũ.

### URL

| Mục | URL |
|---|---|
| Web app | <http://localhost:8088> |
| Gateway health | <http://localhost:8080/health/ready> |
| Gateway API root | <http://localhost:8080> |
| Grafana | <http://localhost:3010> |
| Prometheus | <http://localhost:9095> |
| Alertmanager | <http://localhost:9096> |
| Tempo | <http://localhost:3205> |
| Loki | <http://localhost:3105> |
| RabbitMQ Management | <http://localhost:15672> |
| Mongo Express (profile `tools`) | <http://localhost:8089> |

Bật công cụ phụ:

```powershell
docker compose --profile tools up -d mongo-express
```

Grafana dùng `GRAFANA_ADMIN_USER` / `GRAFANA_ADMIN_PASSWORD` trong `.env`. RabbitMQ dùng `RABBITMQ_USER` / `RABBITMQ_PASSWORD`.

---

## 6. Luồng nghiệp vụ chính

1. Người dùng đăng nhập qua Identity, nhận JWT.
2. Catalog trả danh sách sản phẩm; có thể chuyển `mode=optimized` hoặc `mode=naive`.
3. Khách bấm mua:
   - `POST /api/orders` kèm header `Idempotency-Key`.
   - Orders gọi Catalog reserve stock.
   - Orders gọi Payments authorize.
   - Orders lưu order + outbox event.
   - Outbox dispatcher publish `order.created`.
   - Notifications consume và tạo inbox item.
4. Nếu Payments fail:
   - Orders gọi Catalog release stock.
   - Order được đánh dấu failed.
   - Không có notification thành công.
5. Cùng `Idempotency-Key` gửi lại trả **HTTP 200** và đúng order cũ; lần đầu trả **201**.

Endpoint chính:

```text
POST /api/auth/login
POST /api/auth/register
GET  /api/auth/me

GET  /api/products?search=&category=&page=&pageSize=&mode=optimized|naive
GET  /api/products/categories
GET  /api/products/{id}
GET  /api/products/lab/explain?mode=&search=      (Admin)

POST /api/orders                                   (Bearer + Idempotency-Key)
GET  /api/orders
GET  /api/orders/{id}
GET  /api/orders/admin/all                         (Admin)
GET  /api/orders/admin/stats                       (Admin)

GET  /api/notifications
GET  /api/notifications/unread-count
POST /api/notifications/{id}/read

GET/POST/DELETE /api/ops/{catalog|orders|payments|notifications}/chaos   (Admin)
```

---

## 7. Query optimization lab

Catalog có 2 chế độ:

| Mode | Cách query | Kỳ vọng |
|---|---|---|
| `optimized` | MongoDB `$text` trên `ix_products_text` | `IXSCAN`/`TEXT_MATCH`, ít docsExamined |
| `naive` | Regex không neo đầu chuỗi trên `name`/`description` | `COLLSCAN`, docsExamined xấp xỉ toàn bộ collection |

Trên UI: đăng nhập admin → **Ops** → phần **Query lab**.

Gọi API trực tiếp:

```powershell
$login = Invoke-RestMethod -Method Post `
  -Uri http://localhost:8080/api/auth/login `
  -ContentType application/json `
  -Body '{"email":"admin@cloudmart.local","password":"Admin123!"}'

$headers = @{ Authorization = "Bearer $($login.accessToken)" }

Invoke-RestMethod -Headers $headers `
  -Uri "http://localhost:8080/api/products/lab/explain?mode=optimized&search=Headphones" |
  Select-Object mode, totalDocsExamined, totalKeysExamined, executionTimeMillis, planStages

Invoke-RestMethod -Headers $headers `
  -Uri "http://localhost:8080/api/products/lab/explain?mode=naive&search=Headphones" |
  Select-Object mode, totalDocsExamined, totalKeysExamined, executionTimeMillis, planStages
```

Bài tập gợi ý:

1. Ghi baseline `docsExamined`, `keysExamined`, `executionTimeMillis`.
2. Chạy k6 browse với `MODE=optimized`, sau đó `MODE=naive` (xem mục 10), rồi so sánh p95 của hai mode trên dashboard **CloudMart Query Lab**.
3. Thử `search=Wireless`, `search=usb-c`, `search=Pro`.
4. Giải thích vì sao regex không dùng được text index và khi nào cần Atlas Search / wildcard index.
5. Thử thêm filter `category` + `minPrice` và đọc plan stages.

---

## 8. Chaos lab

Mọi endpoint chaos cần **Admin JWT**. Preset có thể tự hết hạn bằng `durationSeconds`.

| Preset | Tác dụng |
|---|---|
| `off` / `reset` | Xóa toàn bộ chaos |
| `latency-2s` | Delay 2 giây mỗi request |
| `latency-5s` | Delay 5 giây mỗi request |
| `errors-100` | 100% request trả 503 |
| `flaky-30` | 30% request trả 503 |
| `fail-next-5` | 5 request tiếp theo trả 503 rồi tự hết |

Ví dụ:

```powershell
# Bật latency 2s cho Catalog
Invoke-RestMethod -Method Post -Headers $headers -ContentType application/json `
  -Uri http://localhost:8080/api/ops/catalog/chaos `
  -Body '{"preset":"latency-2s","durationSeconds":120}'

# Xem trạng thái
Invoke-RestMethod -Headers $headers -Uri http://localhost:8080/api/ops/catalog/chaos

# Reset
Invoke-RestMethod -Method Delete -Headers $headers `
  -Uri http://localhost:8080/api/ops/catalog/chaos
```

Response lỗi do chaos có header `X-Chaos-Injected` và `traceId` trong Problem Details. Đây là hành vi cố ý, không phải bug.

Các kịch bản drill chi tiết nằm trong [`docs/labs.md`](docs/labs.md).

---

## 9. Observability

### Grafana dashboards

| Dashboard | UID | Nội dung |
|---|---|---|
| CloudMart Overview | `cloudmart-overview` | Golden signals, throughput, errors, latency |
| CloudMart Query Lab | `cloudmart-query-lab` | So sánh optimized/naive, search duration |
| CloudMart Infrastructure | `cloudmart-infrastructure` | Mongo, RabbitMQ, collector, blackbox |
| CloudMart SLO | `cloudmart-slo` | SLO, error budget, probe success |

### PromQL mẫu

```promql
# Request rate theo service
sum by (service_name) (rate(http_server_request_duration_seconds_count[5m]))

# Tỷ lệ 5xx
cloudmart:http_errors:ratio5m

# p95 latency
cloudmart:http_latency_p95:5m

# Outbox còn pending
sum(cloudmart_outbox_pending)

# RabbitMQ queue ready
sum by (rabbitmq_queue_name) (rabbitmq_message_current{state="ready"})

# Probe success
probe_success{job=~"blackbox-.*"}
```

### Trace và log

- Mỗi response có `X-Trace-Id`; UI Orders hiển thị và cho copy trace id.
- Tempo: tìm theo service `order-service`, `catalog-service`, `notification-service`.
- Loki: query `{service_name="order-service"} |= "error"`, hoặc dán trace id vào search.
- Từ một trace trong Tempo có link sang Loki và Prometheus; từ log có `TraceId` link sang Tempo.

### Alert

Các alert đã provision: `PublicEndpointDown`, `TelemetryPipelineDown`, `HighHttpErrorRate`, `HighHttpLatencyP95`, `OrderFailureRateHigh`, `OutboxBacklog`, `NotificationConsumerDisconnected`, `RabbitQueueBacklog`.

Xem tại <http://localhost:9096>. Alertmanager không gửi email/Slack mặc định; thêm receiver trong `infra/alertmanager/alertmanager.yml` nếu muốn.

---

## 10. Load test bằng k6

Baseline đã hiệu chuẩn cho máy lab 2 CPU / 4 GB:

```powershell
docker compose --profile load run --rm `
  -e BROWSE_RPS=1 -e ORDER_RPS=1 -e DURATION=45s load-test
```

Kỳ vọng: `checks` 100%, `HTTP failed` 0%, browse p95 <1s, orders p95 <2.5s.
Tham chiếu trên máy lab: browse p95 ~250–700ms, orders p95 ~150–800ms (dao động
theo CPU và tải của observability). Ngưỡng nằm trong `loadtest/k6.js`; k6 trả
exit code khác 0 nếu vi phạm.

Tăng tải khi máy khỏe hơn:

```powershell
docker compose --profile load run --rm `
  -e BROWSE_RPS=2 -e ORDER_RPS=1 -e DURATION=3m load-test
```

So sánh hai query plan dưới cùng một workload (Lab 1):

```powershell
docker compose --profile load run --rm `
  -e MODE=naive -e BROWSE_RPS=1 -e ORDER_RPS=0 -e DURATION=10s load-test
```

`MODE=optimized` (mặc định) dùng text index; `MODE=naive` chạy regex/COLLSCAN.
Lần chạy naive có thể fail threshold — đó chính là điều cần quan sát. Chỉ chạy
ngắn và khi stack đang rảnh: mỗi request naive vừa count vừa fetch bằng
COLLSCAN, có thể mất 10–15s trên máy 2 vCPU.

Chạy local nếu đã cài k6:

```powershell
k6 run loadtest/k6.js
$env:BASE_URL="http://localhost:8080"; $env:MODE="optimized"; $env:BROWSE_RPS="1"; $env:ORDER_RPS="1"; $env:DURATION="45s"; k6 run loadtest/k6.js
```

Lưu ý:

- Rate limit gateway là **300 request/phút/IP**. Giữ `BROWSE_RPS + ORDER_RPS < 5` nếu chạy từ một IP, nếu không bạn đang test nhánh 429 chứ không phải latency của service.
- Script tự tạo một sản phẩm stock lớn để không làm cạn catalog seed.
- Browse baseline chỉ lấy page 1–5. Deep pagination kèm `$text` (page 20–50) là drill query lab: mỗi query có thể mất 8–12s trên 2 vCPU và làm đói order/payment, nên không đưa vào SLO baseline.
- Output tóm tắt ở cuối; file chi tiết ở `loadtest/results/summary.json` (đã gitignore).

---

## 11. Smoke test end-to-end

```powershell
pwsh -File scripts/smoke.ps1
```

Nếu máy chỉ có Windows PowerShell 5.1 (không có `pwsh`):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\smoke.ps1
```

Script kiểm tra:

- Gateway readiness.
- Đăng nhập admin/customer và `/api/auth/me`.
- Catalog list/categories.
- Explain optimized vs naive (assert naive scan nhiều document hơn).
- Tạo order + replay cùng `Idempotency-Key` (201 → 200, cùng id).
- Đọc order, admin stats.
- Chờ notification từ RabbitMQ và mark-read.
- Bật latency chaos, đo delay, reset và xác nhận sạch.

Tùy chọn:

```powershell
pwsh -File scripts/smoke.ps1 -GatewayUrl http://localhost:8080 -SkipChaos
```

Nếu mật khẩu seed đã đổi, truyền `-AdminPassword`, `-CustomerPassword` hoặc đặt `SMOKE_ADMIN_PASSWORD` / `SMOKE_CUSTOMER_PASSWORD`.

---

## 12. Cloudflare (tùy chọn)

Lab chạy local không cần Cloudflare. Khi muốn public demo:

1. Tạo Tunnel trong Cloudflare Zero Trust.
2. Thêm token vào `.env`: `CLOUDFLARE_TUNNEL_TOKEN=...`.
3. Cấu hình Public Hostname:
   - `app.<domain>` → `http://web:80`
   - `grafana.<domain>` → `http://grafana:3000`
4. Bật profile:

```powershell
docker compose --profile cloudflare up -d cloudflared
```

5. Đặt `WEB_ORIGIN=https://app.<domain>` và `GRAFANA_ROOT_URL=https://grafana.<domain>` rồi recreate gateway/grafana.

Chi tiết Tunnel, Access, Pages, WAF và Cache Rules: [`docs/cloudflare.md`](docs/cloudflare.md).

---

## 13. Cấu trúc thư mục

```text
cloudmart/
├─ backend/
│  ├─ CloudMart.slnx
│  ├─ Directory.Build.props / Directory.Packages.props
│  ├─ Dockerfile
│  └─ src/
│     ├─ BuildingBlocks/      # auth, Mongo, OTel, Serilog, chaos, RabbitMQ
│     ├─ Identity/
│     ├─ Catalog/
│     ├─ Orders/
│     ├─ Payments/
│     ├─ Notifications/
│     └─ Gateway/
├─ web/                       # Angular 21 + nginx
├─ infra/
│  ├─ otel-collector/
│  ├─ prometheus/
│  ├─ alertmanager/
│  ├─ blackbox/
│  ├─ tempo/
│  ├─ loki/
│  └─ grafana/
├─ loadtest/k6.js
├─ scripts/smoke.ps1
├─ docs/
│  ├─ labs.md
│  └─ cloudflare.md
├─ docker-compose.yml
├─ .env.example
└─ README.md
```

---

## 14. Troubleshooting

| Triệu chứng | Nguyên nhân / cách xử lý |
|---|---|
| `docker` treo, `502 Bad Gateway`, `driver not connecting` | Docker Desktop backend bị treo. Thoát Docker Desktop rồi mở lại; kiểm tra `docker info`. |
| Build fail `MSB1009` | Dockerfile cũ dùng sai đường dẫn project. Dùng Dockerfile hiện tại (tự tìm `.csproj` bằng `find`). |
| Build rất chậm / BuildKit crash | Build tuần tự: `$env:COMPOSE_PARALLEL_LIMIT=1; docker compose build`. Tăng RAM cho Docker. |
| `Set JWT_KEY in .env` | Chưa tạo `.env` hoặc thiếu biến. Copy từ `.env.example`, `JWT_KEY` phải ≥ 32 ký tự. |
| Web mở được nhưng catalog trống | Catalog đang seed 20k sản phẩm. `docker compose logs -f catalog`; chờ `Catalog seed finished`. |
| Login sai dù đúng mật khẩu | DB đã seed từ trước với mật khẩu khác. Đổi `SEED_*` không có tác dụng; reset volume hoặc tạo user mới. |
| 429 Too Many Requests | Rate limit gateway 300/phút/IP (login 20/phút/IP). Giảm tải hoặc chờ cửa sổ trượt. |
| Order trả 502/503/504 | 502 = downstream trả lỗi; 503 = circuit breaker đang mở; 504 = downstream quá timeout. Kiểm tra chaos (`GET /api/ops/.../chaos`), health Catalog/Payments và trace id trong response. |
| Order thành công nhưng không có notification | RabbitMQ hoặc Notifications consumer down; xem `OutboxBacklog`, `NotificationConsumerDisconnected`, `docker compose logs notifications`. |
| `OutboxBacklog` kéo dài | RabbitMQ không nhận publish hoặc dispatcher lỗi. `docker compose logs orders rabbitmq`. |
| Grafana mất dashboard | Provisioning chỉ chạy khi khởi động; `docker compose restart grafana`, xem log provisioning. |
| Đổi mật khẩu Grafana không có hiệu lực | Grafana chỉ áp `GF_SECURITY_ADMIN_PASSWORD` lần đầu với volume cũ. Xóa `grafana-data` hoặc đổi trong UI. |
| Mongo auth fail sau khi đổi `.env` | Password root chỉ được tạo lần đầu với volume. Reset bằng `docker compose down -v` (mất dữ liệu lab). |
| OTel collector log `server selection error ... EOF` lúc startup | Race với Mongo khi collector khởi động. Nếu lặp lại liên tục, kiểm tra `MONGO_USER`/`MONGO_PASSWORD` và restart collector. |
| OTel collector log `Unauthorized ... $indexStats` mỗi 60s | Receiver MongoDB quét cả `admin.system.*`; Mongo không cho `$indexStats` trên system collection. Đây là warning không fatal, metric index-access đã tắt trong `infra/otel-collector/config.yaml`. Bỏ qua hoặc dùng user chỉ đọc database nghiệp vụ. |
| Tempo log `distributor ... 127.0.0.1:9095 DeadlineExceeded` | Tempo cần `server.grpc_listen_port: 9095` cho gRPC nội bộ (metrics-generator). Đã cấu hình trong `infra/tempo/tempo.yaml`; không đổi port này nếu vẫn dùng OTLP 4317/4318. |
| Tempo không có trace | Kiểm tra `docker compose logs otel-collector`; gọi một request mới; xem `up{job="otel-collector"}` trong Prometheus. |

---

## 15. Bảo mật và giới hạn của lab

- `.env` chứa secret và đã được `.gitignore`; không commit.
- Cổng Mongo/Rabbit/Prometheus/Grafana chỉ bind `127.0.0.1`.
- Không expose trực tiếp Gateway ra Internet nếu chưa có Cloudflare Access/WAF; header `CF-Connecting-IP` chỉ đáng tin khi request đi qua Cloudflare.
- JWT key mặc định trong `.env.example` là placeholder, phải đổi.
- Lab dùng HTTP nội bộ; production cần TLS, secret manager, backup, replication, network policy và tách DB thật.
- Chaos có thể làm hỏng flow đang chạy; luôn reset sau drill.
