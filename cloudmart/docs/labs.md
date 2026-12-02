# CloudMart — Incident & Performance Labs

Tài liệu này là runbook thực hành cho các drill trong CloudMart lab. Mỗi lab đều có
**giả thuyết → thao tác → tín hiệu cần quan sát → tiêu chí hoàn thành → cleanup**.
Mục tiêu không phải là "làm hỏng hệ thống", mà là luyện phản xạ:

- phát hiện sự cố bằng triệu chứng người dùng thấy;
- khoanh vùng bằng golden signals, trace và log;
- giảm thiểu tác động trước khi tìm root cause;
- xác nhận hồi phục bằng số liệu, không bằng cảm giác;
- viết postmortem không đổ lỗi.

> **Nguyên tắc an toàn:** mọi drill đều chạy trên Docker local. Không bật chaos
> trên môi trường có người dùng thật. Luôn chạy phần cleanup ở cuối mỗi lab, kể cả
> khi lab thất bại giữa chừng.

---

## 0. Chuẩn bị chung

### 0.1. Khởi động stack

```powershell
cd cloudmart
docker compose up -d
docker compose ps
```

Chờ đến khi `gateway`, `web`, `catalog`, `orders`, `payments`, `notifications`,
`mongo`, `rabbitmq` đều `healthy`. Lần đầu catalog seed 20.000 sản phẩm nên có thể
mất 1–2 phút.

Kiểm tra nhanh:

```powershell
Invoke-RestMethod http://localhost:8080/health/live
Invoke-RestMethod http://localhost:8080/health/ready
(Invoke-WebRequest http://localhost:8088 -UseBasicParsing).StatusCode
```

| Thành phần | URL | Ghi chú |
|---|---|---|
| Web | <http://localhost:8088> | Angular |
| Gateway | <http://localhost:8080> | mọi API đi qua đây |
| Grafana | <http://localhost:3010> | `admin` / `GRAFANA_ADMIN_PASSWORD` trong `.env` |
| Prometheus | <http://localhost:9095> | targets, alerts, PromQL |
| Alertmanager | <http://localhost:9096> | alert đang firing |
| Tempo | <http://localhost:3205> | trace (qua Grafana) |
| Loki | <http://localhost:3105> | log (qua Grafana) |
| RabbitMQ | <http://localhost:15672> | `cloudmart` / `RABBITMQ_PASSWORD` |
| Mongo Express | <http://localhost:8089> | chỉ khi bật profile `tools` |

### 0.2. Lấy token và tạo helper

Chạy trong **cùng một cửa sổ PowerShell** để các biến còn sống:

```powershell
$gw = "http://localhost:8080"

$admin = Invoke-RestMethod -Method Post -Uri "$gw/api/auth/login" `
  -ContentType application/json `
  -Body '{"email":"admin@cloudmart.local","password":"Admin123!"}'
$ah = @{ Authorization = "Bearer $($admin.accessToken)" }

$customer = Invoke-RestMethod -Method Post -Uri "$gw/api/auth/login" `
  -ContentType application/json `
  -Body '{"email":"customer@cloudmart.local","password":"Customer123!"}'
$ch = @{ Authorization = "Bearer $($customer.accessToken)" }

# Sản phẩm mặc định cho các lab tạo order.
$product = (Invoke-RestMethod "$gw/api/products?page=1&pageSize=1&mode=optimized").items[0]
```

Helper chaos (Admin JWT):

```powershell
function Set-Chaos {
  param([string]$Service, [string]$Preset, [int]$Seconds = 0)
  $body = @{ preset = $Preset }
  if ($Seconds -gt 0) { $body.durationSeconds = $Seconds }
  Invoke-RestMethod -Method Post -Headers $ah -ContentType application/json `
    -Uri "$gw/api/ops/$Service/chaos" -Body ($body | ConvertTo-Json)
}

function Get-Chaos {
  param([string]$Service)
  Invoke-RestMethod -Headers $ah -Uri "$gw/api/ops/$Service/chaos"
}

function Reset-Chaos {
  param([string]$Service)
  Invoke-RestMethod -Method Delete -Headers $ah -Uri "$gw/api/ops/$Service/chaos"
}
```

Reset tất cả trước khi bắt đầu bất kỳ lab nào:

```powershell
'catalog','orders','payments','notifications' | ForEach-Object { Reset-Chaos $_ }
```

### 0.3. Bản đồ tín hiệu

| Câu hỏi | Nơi xem |
|---|---|
| Hệ thống còn sống? | Grafana **CloudMart Overview**, `probe_success`, `/health/ready` |
| Lỗi bao nhiêu %? | `cloudmart:http_errors:ratio5m`, alert `HighHttpErrorRate` |
| Chậm ở đâu? | p95 theo service, trace waterfall trong Tempo |
| Lỗi cụ thể là gì? | Loki `{service_name="..."} |= "error"`, Problem Details + `traceId` |
| Queue/outbox có kẹt? | `cloudmart_outbox_pending`, `rabbitmq_message_current{state="ready"}` |
| Query nào đắt? | `GET /api/products/lab/explain`, dashboard **CloudMart Query Lab** |
| Ai gây lỗi? | header `X-Chaos-Injected`, `chaos.type` trong metric |

### 0.4. Quy ước đọc kết quả

- Mỗi response có `X-Trace-Id`. Giữ lại trace id khi báo cáo sự cố.
- Response lỗi do chaos có `X-Chaos-Injected` và `traceId` trong Problem Details.
  Đây là hành vi cố ý, không phải bug cần sửa.
- Alert có `for:` 2–5 phút. Muốn thấy alert firing phải giữ chaos đủ lâu hoặc hạ
  ngưỡng tạm thời; đừng kết luận "alert hỏng" sau 30 giây.
- Dashboard dùng dữ liệu Prometheus đã scrape; cho phép trễ 15–30 giây.

---

## Lab 1 — Query optimization: regex COLLSCAN vs text index

**Giả thuyết:** tìm kiếm bằng regex không neo đầu chuỗi buộc MongoDB quét toàn bộ
collection; text index chỉ đọc các document khớp. Với 20.000 sản phẩm, chi phí đọc
khác nhau rõ rệt dù kết quả trả về tương tự.

### Thực hiện

1. Gọi explain cho hai mode:

```powershell
$optimized = Invoke-RestMethod -Headers $ah `
  -Uri "$gw/api/products/lab/explain?mode=optimized&search=Headphones"
$naive = Invoke-RestMethod -Headers $ah `
  -Uri "$gw/api/products/lab/explain?mode=naive&search=Headphones"

$optimized | Select-Object mode, totalDocsExamined, totalKeysExamined, nReturned, executionTimeMillis, planStages
$naive     | Select-Object mode, totalDocsExamined, totalKeysExamined, nReturned, executionTimeMillis, planStages
```

2. So sánh và ghi vào bảng:

| Chỉ số | optimized | naive | Ý nghĩa |
|---|---|---|---|
| `planStages` | `TEXT_MATCH` (+ `IXSCAN`) | `COLLSCAN` | có dùng text index hay không |
| `totalDocsExamined` | ~vài nghìn | ~20.000 | số document phải đọc |
| `totalKeysExamined` | >0 | 0 | số index key phải đọc |
| `executionTimeMillis` | thấp hơn | cao hơn | chi phí thực tế |

3. Thử các từ khóa khác: `Wireless`, `usb-c`, `Pro`, `camera`. Dự đoán trước khi
   chạy: từ càng phổ biến thì optimized càng đọc nhiều document, nhưng vẫn không
   quét toàn bộ collection.

4. Tạo tải đọc và so sánh hai mode dưới cùng workload:

```powershell
docker compose --profile load run --rm `
  -e BROWSE_RPS=1 -e ORDER_RPS=0 -e DURATION=45s load-test

docker compose --profile load run --rm `
  -e MODE=naive -e BROWSE_RPS=1 -e ORDER_RPS=0 -e DURATION=10s load-test
```

Lần chạy `MODE=naive` có thể fail threshold p95 — đó chính là bằng chứng cần thu
thập, không phải lỗi của lab. Chỉ chạy ngắn khi stack rảnh: naive vừa count vừa
fetch bằng COLLSCAN, mỗi request có thể mất 10–15s trên máy 2 vCPU.

5. Mở Tempo, tìm span `catalog.search`, xem attribute `query.mode` và thời gian.
   Mở Loki:

```logql
{service_name="catalog-service"} |= "query.mode"
```

### Kỳ vọng

- `naive` có `COLLSCAN`, `totalDocsExamined` xấp xỉ tổng số sản phẩm.
- `optimized` có `TEXT_MATCH`, `totalDocsExamined` thấp hơn đáng kể.
- p95 của browse thấp hơn khi chạy mode optimized; nếu chưa thấy khác biệt, tăng
  `BROWSE_RPS` vừa phải (xem giới hạn rate limit bên dưới) hoặc tăng `DURATION`.

### Câu hỏi

1. Vì sao regex `contains` không dùng được text index?
2. Khi nào text index không đủ (tìm theo tiền tố, fuzzy, tiếng Việt có dấu)?
3. Nếu thêm filter `category` + `minPrice`, nên tạo compound index nào?
4. Tại sao `page=2` có thể đắt hơn `page=1`?

### Cleanup

Không cần reset. Nếu đã chạy k6 thì để job tự kết thúc.

---

## Lab 2 — Catalog chậm 2 giây: p95, trace và alert

**Giả thuyết:** delay 2 giây ở Catalog làm p95 của browse tăng gần 2 giây; trace
chỉ ra chính xác span bị chậm; nếu duy trì đủ lâu, `HighHttpLatencyP95` firing.

> Không tạo order trong lab này. Chaos latency áp dụng cho **mọi** request Catalog,
> kể cả reserve/release stock; retry của Orders có thể làm nhiễu bài học.

### Thực hiện

1. Bật latency 2 giây trong 10 phút (đủ để alert `for: 5m` firing):

```powershell
Set-Chaos -Service catalog -Preset latency-2s -Seconds 600
Get-Chaos -Service catalog
```

2. Đo một request browse:

```powershell
Measure-Command {
  Invoke-RestMethod "$gw/api/products?page=1&pageSize=20&mode=optimized" | Out-Null
} | Select-Object TotalSeconds
```

3. Kiểm tra header:

```powershell
(Invoke-WebRequest "$gw/api/products?pageSize=1" -UseBasicParsing).Headers['X-Chaos-Injected']
```

4. Mở **CloudMart Overview**, xem p95 của `catalog-service` tăng lên ~2s. Mở Tempo,
   tìm trace chậm, xem span `catalog.search` có duration tương ứng. Mở Loki:

```logql
{service_name="catalog-service"} |= "chaos"
```

5. Sau khoảng 5 phút, kiểm tra Prometheus:

```promql
ALERTS{alertname="HighHttpLatencyP95"}
```

hoặc mở <http://localhost:9096>.

### Kỳ vọng

- Response vẫn `200` nhưng mất ~2 giây.
- `X-Chaos-Injected: latency`.
- p95 Catalog ~2s; dashboard và trace khớp nhau.
- `HighHttpLatencyP95` chuyển `pending` rồi `firing` sau 5 phút nếu chaos còn hiệu lực.
- Không có lỗi 5xx; đây là sự cố latency, không phải outage.

### Câu hỏi

1. Người dùng bị ảnh hưởng ở endpoint nào trước tiên?
2. Nếu Catalog chậm 2s và Orders có timeout 2s, chuyện gì xảy ra với order?
3. Biện pháp giảm thiểu tức thời nào có thể làm mà không cần deploy?
4. Vì sao alert dùng `for: 5m` thay vì báo ngay?

### Cleanup

```powershell
Reset-Chaos -Service catalog
```

---

## Lab 3 — Payments lỗi 100%: order thất bại và compensation

**Giả thuyết:** Payments trả 503 liên tục làm Orders trả `502`; stock đã reserve
được release; không có order "Confirmed" rác; trace cho thấy span payment lỗi.

### Thực hiện

1. Chọn một sản phẩm còn stock và ghi lại stock:

```powershell
$product = (Invoke-RestMethod "$gw/api/products?page=1&pageSize=1&mode=optimized").items[0]
$before = (Invoke-RestMethod "$gw/api/products/$($product.id)").stock
$product | Select-Object id, name, stock
```

2. Bật lỗi 100% cho Payments:

```powershell
Set-Chaos -Service payments -Preset errors-100
```

3. Tạo order và xem response lỗi (giữ nguyên body để thấy Problem Details):

```powershell
$payload = @{ productId = $product.id; quantity = 1 } | ConvertTo-Json -Compress
curl.exe -s -i -X POST "$gw/api/orders" `
  -H "Authorization: Bearer $($customer.accessToken)" `
  -H "Content-Type: application/json" `
  -H "Idempotency-Key: lab-pay-$([guid]::NewGuid())" `
  -d $payload
```

4. Kiểm tra stock sau 2–3 giây:

```powershell
Start-Sleep -Seconds 3
(Invoke-RestMethod "$gw/api/products/$($product.id)").stock
```

5. Xem trace của request lỗi (dùng `traceId` trong body hoặc `X-Trace-Id`) và log:

```logql
{service_name="order-service"} |= "compensat"
{service_name="payment-service"} |= "chaos"
```

6. Kiểm tra metric:

```promql
sum(rate(cloudmart_orders_failed_total[5m]))
cloudmart:http_errors:ratio5m{service_name="order-service"}
```

### Kỳ vọng

- HTTP `502` với title kiểu "Payment failed" / "A downstream service failed…".
- `X-Chaos-Injected: error` trên response từ Payments (được gateway/Orders giữ lại
  tùy đường đi; nếu không thấy, xem header ở response trực tiếp từ Payments).
- Stock sau đó **bằng** stock trước đó (compensation release thành công).
- Không có order mới ở trạng thái `Confirmed` cho lần thử này.
- `cloudmart_orders_failed_total` tăng; log có thông điệp compensation.
- `HighHttpErrorRate` có thể firing sau 5 phút nếu tiếp tục bắn request.

### Câu hỏi

1. Order đã được ghi vào Mongo trước hay sau khi payment thành công?
2. Nếu release stock cũng lỗi thì điều gì xảy ra? Log nào cần tìm?
3. Vì sao trả `502` thay vì `500` hoặc `409`?
4. Làm sao đảm bảo client retry không tạo hai order?

### Cleanup

```powershell
Reset-Chaos -Service payments
```

---

## Lab 4 — Notifications down: order vẫn nhận, thông báo bị trễ

**Giả thuyết:** Orders không phụ thuộc synchronous vào Notifications. Khi consumer
chết, order vẫn `201`, message nằm trong RabbitMQ; khi consumer trở lại, notification
được xử lý bù. Đây là bài học về eventual consistency.

### Thực hiện

1. Dừng Notifications:

```powershell
docker compose stop notifications
docker compose ps notifications
```

2. Tạo một order:

```powershell
$payload = @{ productId = $product.id; quantity = 1 } | ConvertTo-Json -Compress
$order = Invoke-RestMethod -Method Post -ContentType application/json `
  -Uri "$gw/api/orders" -Body $payload `
  -Headers @{ Authorization = "Bearer $($customer.accessToken)"; "Idempotency-Key" = "lab-notify-$([guid]::NewGuid())" }
$order | Select-Object id, status, createdAt
```

3. Kiểm tra sức khỏe và hàng đợi:

```powershell
Invoke-RestMethod "$gw/api/orders/admin/stats" -Headers $ah
```

Mở RabbitMQ UI → Queues → queue `cloudmart.notifications` (DLQ:
`cloudmart.notifications.dlq`), hoặc PromQL:

```promql
sum by (rabbitmq_queue_name) (rabbitmq_message_current{state="ready"})
max(cloudmart_rabbitmq_consumer_connected)
```

4. Gọi thử notifications (sẽ lỗi vì service down):

```powershell
curl.exe -s -i "$gw/api/notifications?page=1&pageSize=5" `
  -H "Authorization: Bearer $($customer.accessToken)"
```

5. Khởi động lại và chờ healthy:

```powershell
docker compose start notifications
docker compose ps notifications
Start-Sleep -Seconds 15
```

6. Kiểm tra notification đã được bù:

```powershell
(Invoke-RestMethod -Headers $ch "$gw/api/notifications?page=1&pageSize=5").items |
  Select-Object orderId, title, createdAt
```

### Kỳ vọng

- Bước 2: order vẫn `201` dù Notifications down.
- Bước 4: gateway trả `502`/`503` cho route notifications (service không sẵn sàng).
- Queue `ready` tăng trong lúc consumer down; `cloudmart_rabbitmq_consumer_connected` = 0.
- Sau restart, consumer kết nối lại, queue về 0 và notification xuất hiện.
- Nếu giữ consumer down đủ lâu và queue >100, `RabbitQueueBacklog` firing sau 5 phút.

### Câu hỏi

1. Vì sao Orders không được gọi trực tiếp Notifications bằng HTTP?
2. Nếu message bị xử lý hai lần, điều gì bảo vệ khỏi notification trùng?
3. Thứ tự "order confirmed" và "notification created" có được đảm bảo?
4. Khi nào cần DLQ, và hiện lab đã có DLQ chưa?

### Cleanup

```powershell
docker compose start notifications
```

---

## Lab 5 — RabbitMQ down: outbox backlog và khả năng chịu lỗi ghi

**Giả thuyết:** Orders ghi order + outbox trong cùng Mongo transaction. RabbitMQ
down không làm mất event; outbox giữ message và dispatcher gửi bù khi Rabbit trở
lại. Đổi lại, notification bị trễ và backlog có thể kích hoạt alert.

> Đây là drill nặng nhất. Chạy khi stack đã ổn định và không có load test khác.

### Thực hiện

1. Ghi baseline:

```powershell
$stats = Invoke-RestMethod -Headers $ah "$gw/api/orders/admin/stats"
$stats | Select-Object totalOrders, pendingOutbox
```

2. Dừng RabbitMQ:

```powershell
docker compose stop rabbitmq
```

3. Tạo 12 order (đủ để vượt ngưỡng alert `sum(cloudmart_outbox_pending) > 10`):

```powershell
1..12 | ForEach-Object {
  $payload = @{ productId = $product.id; quantity = 1 } | ConvertTo-Json -Compress
  $key = "lab-outbox-$([guid]::NewGuid())"
  $headers = @{
    Authorization    = "Bearer $($customer.accessToken)"
    "Idempotency-Key" = $key
  }
  try {
    $r = Invoke-RestMethod -Method Post -Headers $headers -ContentType application/json `
      -Uri "$gw/api/orders" -Body $payload
    "OK $($r.id)"
  } catch {
    "FAIL $($_.Exception.Response.StatusCode.value__)"
  }
  Start-Sleep -Milliseconds 300
}
```

4. Xem backlog:

```powershell
Invoke-RestMethod -Headers $ah "$gw/api/orders/admin/stats" |
  Select-Object totalOrders, pendingOutbox
```

```promql
sum(cloudmart_outbox_pending)
sum(rate(cloudmart_rabbitmq_publish_failed_total[5m]))
```

5. Sau 5 phút, kiểm tra `OutboxBacklog`:

```promql
ALERTS{alertname="OutboxBacklog"}
```

6. Khởi động RabbitMQ và theo dõi drain:

```powershell
docker compose start rabbitmq
# chờ healthy
docker compose ps rabbitmq

1..30 | ForEach-Object {
  $s = Invoke-RestMethod -Headers $ah "$gw/api/orders/admin/stats"
  "{0:HH:mm:ss} pendingOutbox={1}" -f (Get-Date), $s.pendingOutbox
  if ($s.pendingOutbox -eq 0) { break }
  Start-Sleep -Seconds 2
}
```

7. Xác nhận notification được bù (có thể cần đợi consumer reconnect):

```powershell
Start-Sleep -Seconds 15
(Invoke-RestMethod -Headers $ch "$gw/api/notifications?page=1&pageSize=10").total
```

### Kỳ vọng

- Trong lúc Rabbit down: order vẫn `201`; `pendingOutbox` tăng dần; publish failed tăng.
- `OutboxBacklog` firing sau 5 phút nếu vẫn >10.
- Collector log có lỗi kết nối RabbitMQ receiver; đây là hệ quả, không phải nguyên nhân.
- Sau khi Rabbit trở lại: `pendingOutbox` giảm về 0, queue được tiêu thụ, notification tăng.
- Không mất order/event.

### Câu hỏi

1. Vì sao outbox nằm trong cùng transaction với order?
2. At-least-once khác exactly-once ở đâu trong luồng này?
3. Nếu dispatcher chết, ai phát hiện và bằng metric nào?
4. Tại sao alert dùng `sum(...) > 10` thay vì `max(...)`?

### Cleanup

```powershell
docker compose start rabbitmq
docker compose start notifications
```

Nếu consumer không tự reconnect sau 60 giây:

```powershell
docker compose restart notifications
```

---

## Lab 6 — Telemetry pipeline down: mù observability

**Giả thuyết:** ứng dụng vẫn phục vụ người dùng khi collector chết, nhưng trace/log
mới bị mất và alert `TelemetryPipelineDown` firing sau 2 phút. Đây là "sự cố của
hệ thống giám sát", không phải sự cố nghiệp vụ.

### Thực hiện

1. Dừng collector:

```powershell
docker compose stop otel-collector
```

2. Kiểm tra ứng dụng vẫn chạy:

```powershell
Invoke-RestMethod "$gw/health/ready"
(Invoke-WebRequest "$gw/api/products?pageSize=1" -UseBasicParsing).StatusCode
```

3. Chờ 2–3 phút rồi kiểm tra:

```promql
up{job=~"otel-collector(-internal)?"}
ALERTS{alertname="TelemetryPipelineDown"}
```

4. Mở Tempo: không có trace mới trong khoảng thời gian collector down. Loki cũng
   không có log mới (các app đã đẩy qua collector).

5. Khởi động lại và xác nhận:

```powershell
docker compose start otel-collector
Start-Sleep -Seconds 20
Invoke-RestMethod "$gw/api/products?pageSize=1" | Out-Null
```

```promql
up{job=~"otel-collector(-internal)?"}
```

Mở Tempo/Loki và tìm trace/log mới.

### Kỳ vọng

- API vẫn `200`; người dùng không bị ảnh hưởng trực tiếp.
- `TelemetryPipelineDown` firing sau `for: 2m`.
- Trace/log mới bị mất trong cửa sổ down (không replay).
- Sau restart, target `up` trở lại và dữ liệu mới xuất hiện.

### Câu hỏi

1. Vì sao không nên để application block khi exporter lỗi?
2. Cần bao nhiêu collector để không mất telemetry khi một instance chết?
3. Làm sao phát hiện "mất telemetry" nếu chính Prometheus cũng chết?

### Cleanup

```powershell
docker compose start otel-collector
```

---

## Lab 7 — Load test và SLO

**Giả thuyết:** với 1 browse RPS + 1 order RPS, browse p95 <1s và order p95
<2.5s; dashboard SLO phản ánh đúng lưu lượng; rate limit của gateway bảo vệ hệ
thống khi tải tăng.

### Thực hiện

1. Chạy baseline 45 giây (đã hiệu chuẩn cho máy 2 CPU / 4 GB):

```powershell
docker compose --profile load run --rm `
  -e BROWSE_RPS=1 -e ORDER_RPS=1 -e DURATION=45s load-test
```

Muốn chạy dài hơn, giữ nguyên RPS và tăng `DURATION`; chỉ tăng RPS nếu máy còn
dư CPU (xem mục Kỳ vọng).

2. Xem summary ở cuối output và `loadtest/results/summary.json`.

3. Mở **CloudMart Overview** và **CloudMart SLO**; so sánh request rate, error rate,
   p95 với ngưỡng k6.

4. Thử vượt rate limit có chủ đích (tùy chọn, ngắn):

```powershell
docker compose --profile load run --rm `
  -e BROWSE_RPS=8 -e ORDER_RPS=2 -e DURATION=30s load-test
```

### Kỳ vọng

- Ở mức 2 RPS tổng, không có `429` đáng kể; k6 thresholds pass (checks 100%,
  HTTP failed 0%, browse p95 <1s, orders p95 <2.5s; máy lab thường
  250–800ms tùy CPU).
- Ở mức 10 RPS từ một IP, gateway trả `429` sau khi vượt 300 request/phút.
- Dashboard cho thấy throughput tăng, latency tăng nhẹ; error rate không tăng nếu
  tải còn trong năng lực máy 2 CPU / 4 GB.

### Lưu ý

- Rate limit gateway là **300 request/phút/IP**. `BROWSE_RPS + ORDER_RPS` phải
  nhỏ hơn ~5 nếu chạy từ một IP, nếu không bạn đang test nhánh `429`.
- k6 tạo một sản phẩm load-test riêng với stock lớn; không làm cạn catalog seed.
- Trên máy yếu, p95 có thể vượt ngưỡng do CPU chứ không do code. Đừng tăng RPS để
  "cho pass": hãy giữ 1+1 và tăng `DURATION`.
- Browse baseline chỉ lấy page 1–5. Deep pagination kèm `$text` (page 20–50) được
  dùng có chủ đích trong Lab 1; trên 2 vCPU mỗi query có thể mất 8–12s và làm đói
  order/payment, nên không đưa vào SLO baseline.

### Cleanup

Job `--rm` tự kết thúc. Không cần reset.

---

## Lab 8 — Game day: sự cố chuỗi

Mục tiêu: luyện phối hợp khi nhiều tín hiệu nhiễu cùng lúc. Chia vai:

- **Incident Commander (IC):** quyết định hướng đi, không tự sửa từng service.
- **Scribe:** ghi timeline, số liệu, quyết định.
- **Operator:** chạy lệnh, bật/tắt chaos, restart service.
- **Comms:** cập nhật "người dùng" mỗi 5 phút.

### Kịch bản

| Thời điểm | Hành động | Mục tiêu quan sát |
|---|---|---|
| T+0 | Bật `latency-2s` cho Catalog, `flaky-30` cho Payments | p95 tăng, một phần order fail |
| T+2 | Dừng Notifications | queue backlog, consumer = 0 |
| T+5 | Chạy k6 nhẹ (2 browse RPS, 1 order RPS) | error budget bị bào mòn |
| T+8 | "Khách hàng" báo đơn lỗi và không thấy thông báo | khoanh vùng bằng trace/log |
| T+10 | Reset Payments, restart Notifications | xác nhận hồi phục từng phần |
| T+12 | Reset Catalog | p95 về bình thường |
| T+15 | Xác nhận outbox/queue về 0, không còn alert | hết sự cố |

### Câu hỏi điều tra

- Triệu chứng đầu tiên là gì: lỗi, chậm, hay thiếu thông báo?
- Service nào là nguyên nhân, service nào chỉ là nạn nhân?
- Biện pháp nào giảm tác động ngay mà không cần root cause?
- Metric nào chứng minh đã hồi phục hoàn toàn?
- Nếu chỉ được xem một dashboard, bạn chọn dashboard nào?

### Cleanup bắt buộc

```powershell
'catalog','orders','payments','notifications' | ForEach-Object { Reset-Chaos $_ }
docker compose start notifications
docker compose start rabbitmq
docker compose ps
```

Kiểm tra lần cuối:

```powershell
Invoke-RestMethod "$gw/health/ready"
Invoke-RestMethod -Headers $ah "$gw/api/orders/admin/stats"
```

---

## 9. Postmortem template

Sau mỗi drill, điền ngắn gọn (không đổ lỗi cá nhân):

```markdown
# Postmortem: <tên sự cố>

## Tóm tắt
- Thời gian bắt đầu/kết thúc:
- Mức độ ảnh hưởng:
- Người dùng bị ảnh hưởng:

## Timeline (UTC+7)
- HH:mm — phát hiện ...
- HH:mm — hành động ...
- HH:mm — hồi phục ...

## Tín hiệu
- Metric:
- Trace:
- Log:
- Alert:

## Root cause
...

## Điều gì đã làm tốt
...

## Điều gì cần cải thiện
...

## Hành động khắc phục
| Việc | Owner | Hạn | Trạng thái |
|---|---|---|---|
```

Tiêu chí chấm điểm gợi ý:

| Mục | Điểm |
|---|---|
| Phát hiện và khoanh vùng đúng trong 10 phút | 3 |
| Giảm thiểu tác động trước khi tìm root cause | 2 |
| Xác nhận hồi phục bằng metric/trace | 2 |
| Timeline và postmortem rõ ràng | 2 |
| Không bỏ sót cleanup (chaos, service, queue) | 1 |

---

## 10. Troubleshooting nhanh

| Hiện tượng | Kiểm tra trước tiên |
|---|---|
| `401` khi gọi explain/chaos | token Admin còn hạn? header `Authorization` đúng? |
| `429` khi load test | đã vượt 300 request/phút/IP; giảm RPS |
| Order `502` dù không bật chaos | Payments/Catalog health, log Orders, trace downstream |
| Không thấy alert | `for:` chưa đủ lâu; Prometheus chưa scrape; xem `ALERTS` |
| Không thấy trace | collector/Tempo down; `up{job="otel-collector"}`; sampling |
| Không thấy log | Loki/collector down; query đúng `service_name` |
| `pendingOutbox` không giảm | RabbitMQ down, dispatcher lỗi, xem log Orders |
| Notification không tới | consumer disconnected, queue backlog, restart Notifications |
| Mongo receiver lỗi `EOF` | cần `tls.insecure: true` trong OTel config (xem README) |
| Dashboard trống | chọn đúng datasource, time range, biến `service` |

Luôn kết thúc bằng:

```powershell
'catalog','orders','payments','notifications' | ForEach-Object { Reset-Chaos $_ }
docker compose ps
```
