# Hệ Thống Đặt Vé Sự Kiện Phân Tán (Đề tài 03)

Bài tập lớn học phần **Phát triển ứng dụng phân tán** — xây dựng bằng **C# / .NET 10**, **ASP.NET Core Minimal API**, **RabbitMQ**, **PostgreSQL (EF Core)** và **Docker Compose**, phát triển trên **Visual Studio Code**.

---

## 1. Kiến trúc hệ thống

```mermaid
flowchart LR
    User["👤 Người dùng (Browser)"] --> Client["ClientWeb (.NET 10)\nPort 5000"]
    Client -->|"HTTP + X-Correlation-Id\n(http://ticket-api:8080)"| API["TicketApi (Minimal API)\nPort 5001"]
    API -->|"1. Lưu Booking (Pending)"| DB[("PostgreSQL 17\nevent_ticketing")]
    API -->|"2. Publish Persistent Msg\n(ticketing.exchange)"| RMQ["RabbitMQ 4\nbooking.requests (Durable)"]
    RMQ -->|"3. Consume (Prefetch=1)"| Worker["BookingWorker\n(.NET 10 Worker Service)"]
    Worker -->|"4. Lock FOR UPDATE\nKiểm tra & trừ vé\nConfirmed / Rejected"| DB
    Worker -.->|"Lỗi tạm thời (<=3 lần)"| RetryQ["booking.requests.retry\n(TTL 5s -> Main Queue)"]
    RetryQ -.-> RMQ
    Worker -.->|"Lỗi vĩnh viễn / quá retry"| DLQ["booking.requests.dlq\n(Dead-Letter Queue)"]
```

### Luồng xử lý chi tiết (Sequence Diagram)

```mermaid
sequenceDiagram
    participant C as ClientWeb
    participant A as TicketApi
    participant D as PostgreSQL
    participant Q as RabbitMQ
    participant W as BookingWorker

    C->>A: POST /bookings (X-Correlation-Id)
    A->>D: INSERT Booking (Status = Pending)
    A->>Q: Publish BookingRequestedMessage (Persistent)
    A-->>C: 202 Accepted (BookingId, Pending)

    loop Polling mỗi 1 giây
        C->>A: GET /bookings/{id}
        A->>D: SELECT Booking
        A-->>C: Pending / Confirmed / Rejected
    end

    Q->>W: Deliver BookingRequestedMessage
    W->>D: BEGIN TRANSACTION
    W->>D: SELECT Booking FOR UPDATE (Idempotency Check)
    W->>D: SELECT Event FOR UPDATE (Anti-Overselling Lock)
    alt AvailableTickets >= Quantity
        W->>D: UPDATE Event (-Quantity), Booking = Confirmed
    else Không đủ vé
        W->>D: UPDATE Booking = Rejected + RejectionReason
    end
    W->>D: COMMIT
    W->>Q: BasicAck
```

---

## 2. Cấu trúc thư mục dự án

```text
.
├── EventTicketing.slnx                 # Solution .NET
├── docker-compose.yml                  # Chạy toàn bộ 5 container qua bridge network
├── .env.example                        # Mẫu biến môi trường
├── .gitignore                          # Bỏ qua bin/, obj/, .env...
├── .dockerignore
├── api-tests.http                      # File test API trực tiếp trên VS Code (REST Client)
├── README.md
├── .vscode/
│   ├── extensions.json                 # Extension khuyến nghị cho VS Code
│   └── tasks.json                      # Task build & docker compose
└── src/
    ├── Shared/                         # Domain, EF Core DbContext, Migrations, Seed, RabbitMQ Topology
    ├── TicketApi/                      # ASP.NET Core Minimal API + HealthCheck + CorrelationId
    ├── BookingWorker/                  # Consumer nền: FOR UPDATE lock, Idempotent, Retry & DLQ
    └── ClientWeb/                      # Web UI đặt vé & polling trạng thái thời gian thực
```

---

## 3. Các kỹ thuật mở rộng đã tích hợp

1. **Chống Overselling & Race Condition (Pessimistic Locking):**
   `BookingWorker` dùng giao dịch PostgreSQL kết hợp `SELECT ... FOR UPDATE` trên bản ghi `Events`, đảm bảo ngay cả khi có nhiều yêu cầu đồng thời (hoặc scale nhiều instance `BookingWorker`), số vé còn lại không bao giờ bị trừ âm.
2. **Idempotent Consumer:**
   Trước khi trừ vé, `BookingWorker` khóa bản ghi `Bookings` (`FOR UPDATE`) và kiểm tra `Status != Pending`. Nếu message bị RabbitMQ gửi trùng (at-least-once delivery), Worker bỏ qua an toàn và `ACK` mà không trừ vé lần 2.
3. **Retry Queue (TTL + DLX) & Dead-Letter Queue (DLQ):**
   - Lỗi tạm thời (ví dụ DB gián đoạn): message được đẩy vào `booking.requests.retry` (TTL 5 giây), hết TTL tự động quay lại `booking.requests` tối đa 3 lần (`x-retry-count`).
   - Lỗi vĩnh viễn (payload hỏng hoặc vượt quá 3 lần retry): message được chuyển vào `booking.requests.dlq` kèm header `x-error-reason` để kiểm tra trên RabbitMQ Management UI.
4. **Health Check & Correlation ID + Structured Logging:**
   - Endpoint `GET /health` kiểm tra đồng thời kết nối **PostgreSQL** và **RabbitMQ**.
   - `CorrelationIdMiddleware` tạo/nhận header `X-Correlation-Id`, gắn vào HTTP Response, RabbitMQ message properties/headers và Log Scope xuyên suốt từ `ClientWeb` → `TicketApi` → `RabbitMQ` → `BookingWorker`.

---

## 4. Hướng dẫn cài đặt & chạy trên Visual Studio Code

### Yêu cầu môi trường
- **Visual Studio Code** + các extension: *C# Dev Kit*, *Docker*, *REST Client* (có sẵn gợi ý trong `.vscode/extensions.json`).
- **Docker Desktop** (đang chạy).
- **.NET 10 SDK** (nếu muốn build/chạy trực tiếp bằng `dotnet` CLI).

### Cách 1: Chạy toàn bộ hệ thống bằng Docker Compose (Khuyến nghị)

Mở terminal trong VS Code (`Ctrl + ~`) và chạy:

```bash
docker compose up --build
```

Sau khi các container khởi động xong (~15–30 giây), truy cập:

| Thành phần | URL | Ghi chú |
|---|---|---|
| **Client Web App** | [http://127.0.0.1:5000](http://127.0.0.1:5000) | Giao diện đặt vé & theo dõi trạng thái real-time |
| **Ticket API** | [http://127.0.0.1:5001/events](http://127.0.0.1:5001/events) | Minimal API (`GET /events`, `POST /bookings`, ...) |
| **API Health Check** | [http://127.0.0.1:5001/health](http://127.0.0.1:5001/health) | Trạng thái kết nối PostgreSQL & RabbitMQ |
| **RabbitMQ Management** | [http://127.0.0.1:15672](http://127.0.0.1:15672) | Tài khoản mặc định: `guest` / `guest` |
| **PostgreSQL** | `127.0.0.1:5432` | DB: `event_ticketing`, User/Pass: `postgres` / `postgres` |

Dừng hệ thống:
```bash
docker compose down
# Hoặc xóa cả dữ liệu volume để seed lại từ đầu:
docker compose down -v
```

### Cách 2: Chạy bằng `dotnet` CLI (chỉ chạy hạ tầng Postgres & RabbitMQ bằng Docker)

```bash
# 1. Khởi chạy PostgreSQL và RabbitMQ
docker compose up -d postgres rabbitmq

# 2. Build solution
dotnet build EventTicketing.slnx

# 3. Mở 3 terminal trong VS Code và chạy từng service:
dotnet run --project src/TicketApi --urls http://127.0.0.1:5001
dotnet run --project src/BookingWorker
dotnet run --project src/ClientWeb --urls http://127.0.0.1:5000
```

---

## 5. Kiểm thử API (`.http` & `curl`)

### Dùng file `api-tests.http` ngay trong VS Code
Mở file `api-tests.http` và nhấn **Send Request** trên từng request (cần extension *REST Client*).

### Hoặc dùng `curl` trong terminal

```bash
# 1. Kiểm tra Health
curl http://127.0.0.1:5001/health

# 2. Lấy danh sách sự kiện
curl http://127.0.0.1:5001/events

# 3. Đặt 2 vé sự kiện Đêm Nhạc Acoustic (kèm Correlation ID)
curl -X POST http://127.0.0.1:5001/bookings \
  -H "Content-Type: application/json" \
  -H "X-Correlation-Id: demo-curl-001" \
  -d "{\"eventId\":\"11111111-1111-1111-1111-111111111111\",\"userId\":\"user-01\",\"userName\":\"Nguyen Van An\",\"quantity\":2}"

# 4. Tra cứu trạng thái đơn đặt vé (thay <BOOKING_ID>)
curl http://127.0.0.1:5001/bookings/<BOOKING_ID>

# 5. Tra cứu danh sách vé của user-01
curl http://127.0.0.1:5001/users/user-01/bookings
```

---

## 6. Kịch bản Demo khả năng chịu lỗi (Bảo vệ bài tập lớn)

### Kịch bản A: Tắt `BookingWorker` — Chứng minh độ bền (Durability & Fault Tolerance)
1. Tắt container `booking-worker`:
   ```bash
   docker compose stop booking-worker
   ```
2. Mở Client Web ([http://127.0.0.1:5000](http://127.0.0.1:5000)) và gửi 2–3 yêu cầu đặt vé.
3. Quan sát:
   - `TicketApi` vẫn hoạt động bình thường, trả về `202 Accepted` với trạng thái **`Pending`**.
   - Mở RabbitMQ Management ([http://127.0.0.1:15672](http://127.0.0.1:15672) → tab **Queues**): thấy queue `booking.requests` đang giữ các message ở trạng thái **Ready** (nhờ Durable Queue + Persistent Message).
4. Bật lại `booking-worker`:
   ```bash
   docker compose start booking-worker
   ```
5. Quan sát:
   - `BookingWorker` tự kết nối lại RabbitMQ, tự động rút toàn bộ message tồn đọng ra xử lý.
   - Trên Client Web, trạng thái đơn đặt vé tự động chuyển từ `Pending` → **`Confirmed`** (hoặc **`Rejected`** nếu hết vé) và số vé còn lại được cập nhật chính xác!

### Kịch bản B: Kiểm thử chống Overselling
1. Chọn sự kiện **Workshop VIP Kiến Trúc Hệ Thống** (chỉ có **5 vé**).
2. Đặt 3 vé → `Confirmed` (còn 2 vé).
3. Đặt tiếp 4 vé → `Rejected` với lý do: *"Không đủ vé. Yêu cầu 4 vé, nhưng chỉ còn 2 vé."*

### Kịch bản C: Theo dõi Correlation ID xuyên suốt các service
```bash
docker compose logs -f ticket-api booking-worker
```
Gửi một yêu cầu đặt vé có `X-Correlation-Id: trace-demo-999`, sau đó quan sát cùng mã `CorrelationId: trace-demo-999` xuất hiện ở cả log của `TicketApi` lẫn `BookingWorker`.

---

## 7. Gợi ý lộ trình Commit Git cho bài tập lớn

Để lịch sử Git thể hiện rõ quá trình phát triển bài bản:

1. `chore: initialize .NET 10 solution structure, gitignore and VS Code config`
2. `feat(shared): add domain entities, EF Core DbContext, initial migration and event seeding`
3. `feat(shared): configure RabbitMQ durable topology with retry queue and DLQ`
4. `feat(ticket-api): implement Minimal API endpoints, CorrelationId middleware and health checks`
5. `feat(booking-worker): implement idempotent consumer with PostgreSQL FOR UPDATE locking and retry/DLQ`
6. `feat(client-web): build web UI with real-time booking status polling and API proxy`
7. `build(docker): add multi-stage Dockerfiles and docker-compose orchestration`
8. `docs: add README with Mermaid architecture diagrams, API tests and fault-tolerance demo`
