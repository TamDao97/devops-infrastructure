# Cloudflare cho CloudMart

Tài liệu này hướng dẫn public CloudMart lab bằng **Cloudflare Tunnel**, bảo vệ
Grafana bằng **Cloudflare Access**, và tùy chọn host frontend bằng **Cloudflare
Pages**. Lab local **không cần** Cloudflare: chỉ bật khi muốn demo từ xa.

> Dùng domain riêng cho lab. Không trỏ Cloudflare vào máy có dữ liệu thật, không
> public Mongo/RabbitMQ/Prometheus. Cloudflare free tier thay đổi theo thời gian;
> kiểm tra lại giới hạn trong dashboard trước khi trình diễn.

---

## 1. Kiến trúc và phạm vi

### Cách A — Tunnel + web trong Docker (khuyến nghị)

```text
Internet
  │  HTTPS
  ▼
Cloudflare edge (WAF, cache, TLS)
  │  outbound-only tunnel
  ▼
cloudflared (container)
  ├── app.example.com     → http://web:80      (Angular + nginx /api proxy)
  └── grafana.example.com → http://grafana:3000
```

- `app.example.com` phục vụ cả SPA và API qua nginx `/api` → gateway, nên
  **same-origin**, không vướng CORS.
- Chỉ cần một tunnel, hai public hostname.
- Không mở port nào trên router/firewall.

### Cách B — Pages + Tunnel cho API

```text
Cloudflare Pages (app.example.com hoặc cloudmart.pages.dev)
  │  fetch https://api.example.com
  ▼
Cloudflare edge → tunnel → http://gateway:8080
```

- Frontend tĩnh trên Pages; API qua tunnel.
- Phải đặt `apiBaseUrl` tuyệt đối trong `config.json` và cấu hình CORS ở gateway.
- Phù hợp khi muốn tách frontend khỏi máy lab.

### Không public

`mongo`, `rabbitmq`, `prometheus`, `alertmanager`, `tempo`, `loki`, `mongo-express`
chỉ nên ở trong Docker network. Nếu thật sự cần xem từ xa, tạo hostname riêng và
bọc bằng **Access**; tuyệt đối không để public trần.

---

## 2. Chuẩn bị

1. Domain đã thêm vào Cloudflare, nameserver đã trỏ về Cloudflare.
2. Docker stack local chạy khỏe:
   ```powershell
   docker compose ps
   Invoke-RestMethod http://localhost:8080/health/ready
   ```
3. `cloudflared` có trong compose (profile `cloudflare`):
   ```yaml
   cloudflared:
     image: cloudflare/cloudflared:2026.11.0
     profiles: ["cloudflare"]
     command: ["tunnel", "--no-autoupdate", "run"]
     environment:
       TUNNEL_TOKEN: ${CLOUDFLARE_TUNNEL_TOKEN:-}
   ```
4. Quyền quản trị Cloudflare Zero Trust và DNS của zone.

---

## 3. Tạo Tunnel

### 3.1. Tạo trên dashboard

1. Vào **Zero Trust → Networks → Tunnels → Create a tunnel**.
2. Chọn **Cloudflared**, đặt tên `cloudmart-lab`.
3. Chọn môi trường **Docker**; dashboard hiển thị token dạng:
   `eyJhIjoi...` (rất dài).
4. Copy token vào `.env` (không commit):
   ```dotenv
   CLOUDFLARE_TUNNEL_TOKEN=eyJhIjoi...
   ```
5. Trong tab **Public Hostname**, thêm:

   | Subdomain | Domain | Path | Service |
   |---|---|---|---|
   | `app` | `example.com` | (trống) | `http://web:80` |
   | `grafana` | `example.com` | (trống) | `http://grafana:3000` |

   Nếu dùng Cách B, thêm:
   | `api` | `example.com` | (trống) | `http://gateway:8080` |

6. Lưu. Cloudflare tự tạo DNS CNAME (proxied) cho từng hostname.

### 3.2. Kiểm tra token mà không lộ secret

```powershell
if ((Get-Content .env | Select-String '^CLOUDFLARE_TUNNEL_TOKEN=.+').Count -eq 1) {
  "Tunnel token đã có trong .env"
} else {
  "Thiếu CLOUDFLARE_TUNNEL_TOKEN"
}
```

### 3.3. Chạy cloudflared

```powershell
docker compose --profile cloudflare up -d cloudflared
docker compose logs -f cloudflared
```

Log tốt có các dòng tương tự:

```text
INF Registered tunnel connection connIndex=0 ... location=...
INF Updated to new configuration ...
```

`Registered tunnel connection` lặp lại ở nhiều edge location là bình thường.
Trong dashboard, tunnel phải hiện **Healthy**.

---

## 4. Cấu hình ứng dụng cho domain public

### 4.1. Cách A — same-origin qua nginx

Cập nhật `.env`:

```dotenv
WEB_ORIGIN=https://app.example.com
GRAFANA_ROOT_URL=https://grafana.example.com
```

Recreate gateway và Grafana:

```powershell
docker compose up -d --no-deps --force-recreate gateway grafana
```

Kiểm tra CORS (chỉ cần cho lời gọi cross-origin; same-origin vẫn nên đúng):

```powershell
curl.exe -s -D - -o NUL -X OPTIONS "https://app.example.com/api/products" `
  -H "Origin: https://app.example.com" `
  -H "Access-Control-Request-Method: GET"
```

Response phải có `Access-Control-Allow-Origin: https://app.example.com` (hoặc
`*` nếu cấu hình cho phép).

### 4.2. Cập nhật link Ops trong UI

`web/public/config.json` đang trỏ localhost:

```json
{
  "apiBaseUrl": "",
  "grafanaUrl": "http://localhost:3010",
  "prometheusUrl": "http://localhost:9095",
  "alertmanagerUrl": "http://localhost:9096",
  "tempoUrl": "http://localhost:3205",
  "rabbitmqUrl": "http://localhost:15672",
  "mongoExpressUrl": "http://localhost:8089"
}
```

Với Cách A, sửa các URL public (ví dụ `https://grafana.example.com`) rồi rebuild web:

```powershell
docker compose build web
docker compose up -d --no-deps --force-recreate web
```

`apiBaseUrl` để trống vì SPA gọi `/api` cùng origin qua nginx.

### 4.3. Cách B — Pages + API riêng

1. Sửa `web/public/config.json`:
   ```json
   {
     "apiBaseUrl": "https://api.example.com",
     "grafanaUrl": "https://grafana.example.com",
     ...
   }
   ```
2. Cho phép origin của Pages ở gateway. Ví dụ Pages chạy ở
   `https://cloudmart.pages.dev`:
   ```dotenv
   WEB_ORIGIN=https://cloudmart.pages.dev
   ```
   Nếu cần cả custom domain và Pages preview, thêm origin thứ ba bằng compose
   override:
   ```yaml
   services:
     gateway:
       environment:
         Cors__AllowedOrigins__2: https://app.example.com
   ```
3. Recreate gateway:
   ```powershell
   docker compose up -d --no-deps --force-recreate gateway
   ```
4. Kiểm tra preflight từ đúng origin:
   ```powershell
   curl.exe -s -D - -o NUL -X OPTIONS "https://api.example.com/api/orders" `
     -H "Origin: https://cloudmart.pages.dev" `
     -H "Access-Control-Request-Method: POST" `
     -H "Access-Control-Request-Headers: authorization,content-type,idempotency-key"
   ```
   Phải thấy `Access-Control-Allow-Origin` đúng origin và
   `Access-Control-Allow-Headers` có `Idempotency-Key`.

> Angular `HttpClient` mặc định **không** gửi cookie cross-origin. Nếu bật Access
> cho API ở Cách B, cần `withCredentials` và CORS credentials; phức tạp hơn nhiều.
> Khuyến nghị: Access chỉ cho Grafana, API bảo vệ bằng JWT + rate limit.

---

## 5. Cloudflare Access cho Grafana

Grafana chứa dữ liệu vận hành; không nên để public chỉ với mật khẩu.

1. **Zero Trust → Access → Applications → Add an application → Self-hosted**.
2. Application name: `CloudMart Grafana`.
3. Domain: `grafana.example.com`.
4. Policy:
   - Action: **Allow**
   - Include: **Emails** → email của bạn (hoặc group).
   - (Tùy chọn) Require: **Login methods** → One-time PIN / Google.
5. Session duration: 8–24 giờ.
6. Lưu và mở `https://grafana.example.com` trong cửa sổ ẩn danh để kiểm tra
   redirect sang trang đăng nhập Cloudflare Access.

### Bảo vệ app?

- Cách A (same-origin): có thể bật Access cho `app.example.com`; SPA và API cùng
  origin nên cookie Access được gửi kèm. Khi đó mọi script smoke/API cần Access
  session hoặc service token → không phù hợp để chạy `scripts/smoke.ps1` trực tiếp.
- Cách B (cross-origin): tránh Access cho API; nếu bắt buộc, dùng **Service Token**
  và thêm header `CF-Access-Client-Id` / `CF-Access-Client-Secret` ở client.
  Không nhúng service token vào JavaScript public.

### Không public các dịch vụ nội bộ

Nếu cần xem Prometheus/Alertmanager từ xa, tạo hostname riêng và **bắt buộc**
Access. Không thêm public hostname cho Mongo, RabbitMQ management, Mongo Express.

---

## 6. WAF và rate limiting

### 6.1. Bật các lớp cơ bản

1. **SSL/TLS → Overview**: chọn **Full** khi tunnel trỏ tới `http://web:80`;
   bật **Always Use HTTPS**. Chỉ bật HSTS sau khi đã kiểm tra HTTPS ổn định.
2. **SSL/TLS → Edge Certificates**: bật **Automatic HTTPS Rewrites**.
3. **Security → Settings**: Security Level **Medium**; bật **Bot Fight Mode**
   nếu không làm hỏng API client. Nếu Bot Fight Mode challenge `/api/*`, tạo
   WAF skip cho đường API hoặc tắt Bot Fight Mode.
4. **Security → WAF**: bật managed rules nếu gói hiện tại hỗ trợ. Free tier có
   thể chỉ có một phần; kiểm tra dashboard.

### 6.2. Custom rules gợi ý

Tạo trong **Security → WAF → Custom rules** (thứ tự từ trên xuống):

| Rule | Biểu thức gợi ý | Hành động |
|---|---|---|
| Block sensitive paths | `(http.request.uri.path contains "/.env") or (http.request.uri.path contains "/wp-admin") or (http.request.uri.path contains "/.git")` | Block |
| Protect ops endpoint | `(http.request.uri.path matches "^/api/ops/") and not (http.request.headers["authorization"] contains "Bearer")` | Block |
| Challenge login abuse | `(http.request.uri.path eq "/api/auth/login")` | Managed Challenge (nếu không ảnh hưởng smoke) |
| Allow health checks | `(http.request.uri.path matches "^/health")` | Skip managed rules (tùy chọn) |

> `/api/ops/*` đã yêu cầu Admin JWT ở gateway. Rule trên chỉ là lớp giảm nhiễu,
> không thay thế authorization. Không block toàn bộ `/api/ops/*` nếu bạn cần dùng
> UI Ops.

### 6.3. Rate limiting

Gateway đã có giới hạn **300 request/phút/IP** (fixed window cho toàn cục, sliding
window cho auth). Nếu Cloudflare plan hỗ trợ rate limiting rules, thêm lớp ngoài:

- `/api/auth/login`: ví dụ 20 request/phút/IP.
- `/api/*`: ví dụ 600 request/phút/IP (cao hơn gateway để gateway vẫn là nơi
  quyết định cuối cùng).
- Không áp rate limit thấp cho `/api/products` khi đang demo load test.

Nếu plan không có rate limiting, ghi rõ trong báo cáo rằng lớp bảo vệ chính là
gateway; Cloudflare vẫn có WAF và Bot Fight Mode.

---

## 7. Cache Rules

Mục tiêu: cache asset có hash, **không bao giờ** cache API/HTML/config.

### 7.1. Rule bypass (ưu tiên cao nhất)

**Caching → Cache Rules → Create rule**

- Name: `Bypass API and dynamic`
- If incoming requests match:
  ```
  (http.request.uri.path matches "^/api/")
  or (http.request.uri.path matches "^/health")
  or (http.request.uri.path eq "/config.json")
  or (http.request.uri.path eq "/index.html")
  ```
- Then: **Bypass cache**.

### 7.2. Rule cache static assets

- Name: `Cache hashed assets`
- If:
  ```
  (http.request.uri.path matches ".*\.(js|css|woff2|png|jpg|jpeg|svg|ico)$")
  ```
- Then:
  - Cache eligibility: **Eligible for cache**
  - Edge TTL: **1 year** (hoặc theo `Cache-Control` gốc)
  - Browser TTL: **Respect origin TTL**
  - Cache key: mặc định (host + path); không cần query string cho asset có hash.

Angular production build dùng `outputHashing: all`, nên tên file đổi khi nội dung
đổi; cache 1 năm an toàn. `index.html` và `config.json` phải `no-store` (đã có
trong `web/public/_headers` cho Pages và `web/nginx.conf` cho Docker).

### 7.3. Kiểm tra cache

```powershell
curl.exe -s -D - -o NUL "https://app.example.com/main-WEVFJ4QD.js"
curl.exe -s -D - -o NUL "https://app.example.com/api/products?pageSize=1"
curl.exe -s -D - -o NUL "https://app.example.com/index.html"
```

Kỳ vọng:

| URL | `cf-cache-status` |
|---|---|
| file `.js` có hash | `MISS` lần đầu, `HIT` lần sau |
| `/api/*` | `BYPASS` hoặc `DYNAMIC` |
| `/index.html` | `BYPASS`/`DYNAMIC`, `cache-control: no-store` |

---

## 8. Cloudflare Pages (tùy chọn)

### 8.1. Tạo project

Cách nhanh bằng Wrangler:

```powershell
cd cloudmart\web
npm ci
npm run build
npx wrangler pages project create cloudmart-web --production-branch main
npx wrangler pages deploy dist/web/browser --project-name cloudmart-web
```

Hoặc nối Git:

- Framework preset: **Angular**
- Build command: `npm ci && npm run build`
- Build output directory: `dist/web/browser`
- Root directory: `web` (nếu repo chứa cả backend)

`web/public/_redirects` và `web/public/_headers` được Angular copy vào output,
nên Pages có SPA fallback và security headers.

### 8.2. Gắn domain và API

1. Pages project → **Custom domains** → thêm `app.example.com`.
2. Nếu `app.example.com` đang dùng cho Tunnel, chọn hostname khác cho Pages
   (ví dụ `shop.example.com`) để tránh xung đột DNS.
3. Sửa `config.json` với `apiBaseUrl` tuyệt đối và rebuild/deploy lại.
4. Cập nhật `WEB_ORIGIN` ở gateway và kiểm tra CORS.

### 8.3. Giới hạn cần biết

- Pages là static hosting: không chạy `nginx.conf`, không proxy `/api` cùng origin.
- `_headers` chỉ áp dụng cho Pages, không áp dụng cho Docker/nginx.
- Mỗi lần đổi `config.json` phải build/deploy lại (file nằm trong output tĩnh).
- Preview deployment có URL khác; CORS phải cho đúng origin nếu test preview.

---

## 9. Quan sát và đối chiếu sự cố

Gateway đọc header `CF-Ray` và trả lại `X-CF-Ray`; response cũng có
`X-Request-Id` và `X-Trace-Id`. Khi điều tra:

1. Lấy `CF-Ray` từ response hoặc Cloudflare dashboard → **Analytics & Logs**.
2. Lấy `X-Request-Id` để tìm log gateway.
3. Lấy `X-Trace-Id` để mở Tempo; từ trace nhảy sang Loki.
4. So sánh thời điểm với biểu đồ WAF/rate limit của Cloudflare.

Ví dụ:

```powershell
$r = Invoke-WebRequest "https://app.example.com/api/products?pageSize=1" -UseBasicParsing
$r.Headers['CF-Ray']
$r.Headers['X-CF-Ray']
$r.Headers['X-Trace-Id']
```

Lưu ý: nếu request bị Cloudflare chặn trước khi tới tunnel, sẽ **không** có
`X-Trace-Id`; đó là dấu hiệu sự cố nằm ở edge/WAF, không phải trong ứng dụng.

---

## 10. Checklist xác nhận

```powershell
# 1. Tunnel healthy
docker compose ps cloudflared
docker compose logs --tail 50 cloudflared

# 2. Trang chủ và API
curl.exe -s -o NUL -w "app=%{http_code}\n" https://app.example.com/
curl.exe -s -o NUL -w "api=%{http_code}\n" https://app.example.com/api/products?pageSize=1
curl.exe -s -o NUL -w "health=%{http_code}\n" https://app.example.com/health

# 3. Header bảo mật
curl.exe -s -D - -o NUL https://app.example.com/ | Select-String -Pattern "strict-transport|x-content-type|x-frame|referrer"

# 4. Access Grafana (phải redirect)
curl.exe -s -o NUL -w "grafana=%{http_code} redirect=%{redirect_url}\n" https://grafana.example.com/

# 5. Cache
curl.exe -s -D - -o NUL https://app.example.com/main-WEVFJ4QD.js | Select-String "cf-cache-status|cache-control"
```

Kỳ vọng:

- `app=200`, `api=200`, `health=200`.
- Grafana trả `302` sang `https://<team>.cloudflareaccess.com/...`.
- Asset có `cf-cache-status: HIT` sau lần thứ hai; API `BYPASS`.
- Không có lỗi CORS trong DevTools console khi đăng nhập/gọi API.

---

## 11. Troubleshooting

| Hiện tượng | Nguyên nhân thường gặp | Xử lý |
|---|---|---|
| Cloudflare `502 Bad Gateway` | cloudflared không tới được `web:80` / `grafana:3000` | kiểm tra service name, network `cloudmart-net`, container healthy |
| Cloudflare `1033` | tunnel chưa kết nối | xem log cloudflared, token sai/hết hạn, tạo lại tunnel |
| `524` | request quá lâu (gateway/service treo) | kiểm tra trace, chaos latency, timeout; không tăng timeout mù quáng |
| Trang trắng, asset 404 | Pages deploy sai thư mục | deploy `dist/web/browser`, không phải `dist/web` |
| Refresh route con bị 404 | thiếu SPA fallback | kiểm tra `_redirects` (Pages) hoặc `try_files` (nginx) |
| CORS error | origin không nằm trong `Cors__AllowedOrigins__*` | cập nhật `WEB_ORIGIN`, recreate gateway, kiểm tra preflight |
| Login xong lại quay về Access | cookie/redirect loop | kiểm tra Access policy, session, chứng chỉ; thử ẩn danh |
| `config.json` vẫn trỏ localhost | chưa rebuild web sau khi sửa | `docker compose build web && up -d --no-deps web` |
| Asset không cache | Cache Rule bypass hoặc `no-store` | kiểm tra rule order và header origin |
| API bị challenge | Bot Fight Mode/managed challenge | tạo skip rule cho `/api/*` hoặc tắt challenge |

---

## 12. Tắt Cloudflare cho lab

```powershell
docker compose --profile cloudflare stop cloudflared
```

Sau đó (tùy nhu cầu):

1. Xóa public hostname trong tunnel dashboard.
2. Xóa DNS CNAME do tunnel tạo.
3. Revoke token hoặc xóa tunnel nếu không dùng lại.
4. Khôi phục `.env` local:
   ```dotenv
   WEB_ORIGIN=http://localhost:8088
   GRAFANA_ROOT_URL=http://localhost:3010
   ```
5. Recreate gateway/grafana:
   ```powershell
   docker compose up -d --no-deps --force-recreate gateway grafana
   ```

---

## 13. Giới hạn của lab

- Tunnel + Access là giải pháp truy cập, không thay thế backup/HA.
- Lab chạy một máy Docker; Cloudflare không làm cho origin có HA.
- Không dùng tài khoản Cloudflare production cho lab.
- Không public Grafana khi chưa bật Access.
- Không đưa `CLOUDFLARE_TUNNEL_TOKEN`, JWT key, mật khẩu Mongo/Rabbit vào Git.
- Cloudflare free tier có giới hạn về rule, log retention và analytics; với drill
  dài, ưu tiên Prometheus/Grafana/Loki local làm nguồn sự thật.
