# EventTicketing — Hệ thống đặt vé sự kiện phân tán

## Thông tin dự án

| Mục | Thông tin |
| --- | --- |
| Tên dự án | EventTicketing — Hệ thống đặt vé sự kiện phân tán (Distributed Event Ticketing System) |
| Sinh viên thực hiện | Trương Quốc Khánh |
| Mã số sinh viên | DTC245200282 |
| Lớp | CNTT K23A |
| Đề tài | Số 3 — Hệ thống đặt vé sự kiện phân tán |

## Project information

| Field | Details |
| --- | --- |
| Project name | EventTicketing — Distributed Event Ticketing System |
| Student | Trương Quốc Khánh |
| Student ID | DTC245200282 |
| Class | CNTT K23A |
| Topic | No. 3 — Distributed Event Ticketing System |

This repository implements Topic 03: a distributed event ticketing system. A client submits a ticket booking request through the API, which saves a `Pending` booking in PostgreSQL, publishes a persistent message to RabbitMQ, and immediately returns `202 Accepted` while a separate worker processes ticket inventory asynchronously with pessimistic row locking to prevent overselling.

*Kho mã nguồn này triển khai Đề tài 03: hệ thống đặt vé sự kiện phân tán. Người dùng gửi yêu cầu đặt vé qua API, hệ thống lưu đơn ở trạng thái `Pending` trong PostgreSQL, đẩy thông điệp bền vững (persistent message) vào RabbitMQ và trả ngay `202 Accepted`, trong khi một Worker độc lập xử lý kiểm tra & trừ vé bất đồng bộ bằng khóa dòng bi quan (`FOR UPDATE`) để chống bán quá số vé (overselling).*

## Architecture / Kiến trúc hệ thống

```text
Browser -> ClientWeb -> TicketApi -> PostgreSQL (event_ticketing)
                            |               ^
                            v               |
                         RabbitMQ -> BookingWorker
                         (Main / Retry / DLQ)
```

| Project | Responsibility / Vai trò |
| --- | --- |
| `ClientWeb` | Web UI for browsing events, submitting bookings, and polling real-time booking status. / *Giao diện web xem sự kiện, đặt vé và cập nhật trạng thái đơn theo thời gian thực.* |
| `TicketApi` | ASP.NET Core Minimal API exposing event queries, booking submission (`202 Accepted`), health checks, and `X-Correlation-Id` tracing. / *Minimal API cung cấp tra cứu sự kiện, tiếp nhận đặt vé (`202 Accepted`), health check và truy vết `X-Correlation-Id`.* |
| `BookingWorker` | Background consumer processing `booking.requests` with `FOR UPDATE` locking, idempotency checks, retry queue, and dead-letter queue. / *Worker nền xử lý hàng đợi `booking.requests` với khóa `FOR UPDATE`, kiểm tra idempotent, hàng đợi retry và DLQ.* |
| `Shared` | Domain entities (`Event`, `Booking`, `BookingStatus`), EF Core `TicketingDbContext`, migrations, seed data, RabbitMQ topology, and observability constants. / *Chứa thực thể nghiệp vụ, EF Core `DbContext`, migration, dữ liệu mẫu, cấu trúc RabbitMQ và hằng số truy vết.* |

Every request carries an `X-Correlation-Id` header propagated from `ClientWeb` → `TicketApi` → RabbitMQ message headers → `BookingWorker` logs. The worker locks both the `Bookings` row (for idempotency) and the `Events` row (for anti-overselling) inside a single PostgreSQL transaction.

*Mỗi yêu cầu đều gắn header `X-Correlation-Id` xuyên suốt từ `ClientWeb` → `TicketApi` → RabbitMQ → log của `BookingWorker`. Worker khóa đồng thời bản ghi `Bookings` (đảm bảo idempotent) và `Events` (chống overselling) trong cùng một giao dịch PostgreSQL.*

## Technology and prerequisites / Công nghệ và yêu cầu môi trường

- .NET 10 SDK
- Docker Desktop (recommended for running the full 5-container stack or PostgreSQL + RabbitMQ) / *Docker Desktop (khuyến nghị để chạy toàn bộ 5 container hoặc hạ tầng PostgreSQL + RabbitMQ)*
- PostgreSQL 17 (`Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.0, EF Core 10.0.0)
- RabbitMQ 4 (`RabbitMQ.Client` 7.1.2) with Management Plugin
- Visual Studio Code (optional extensions in `.vscode/extensions.json`: C# Dev Kit, Docker, REST Client)

The default PostgreSQL connection targets `localhost:5432` and uses the `event_ticketing` database (`postgres` / `postgres`). Both `TicketApi` and `BookingWorker` must point to the same PostgreSQL database and the same RabbitMQ broker.

*Kết nối PostgreSQL mặc định trỏ tới `localhost:5432`, cơ sở dữ liệu `event_ticketing` (`postgres` / `postgres`). Cả `TicketApi` và `BookingWorker` phải dùng chung cùng một cơ sở dữ liệu PostgreSQL và cùng một RabbitMQ broker.*

## Database setup / Thiết lập cơ sở dữ liệu

When using Docker Compose (`docker compose up --build`), PostgreSQL starts automatically, and `TicketApi` applies EF Core migrations and seeds 4 sample events on startup via `DbInitializer.InitializeAsync`.

*Khi chạy bằng Docker Compose (`docker compose up --build`), PostgreSQL tự động khởi chạy, đồng thời `TicketApi` tự động áp dụng EF Core migration và khởi tạo 4 sự kiện mẫu khi khởi động thông qua `DbInitializer.InitializeAsync`.*

If you run PostgreSQL separately and want to apply migrations manually from the repository root / *Nếu chạy PostgreSQL riêng và muốn chạy migration thủ công từ thư mục gốc*:

```powershell
dotnet ef database update --project src/Shared --startup-project src/TicketApi
```

The schema has `Events` and `Bookings` tables with a one-to-many relationship. Four sample events are seeded automatically when `Events` is empty, including **Workshop VIP Kiến Trúc Hệ Thống** (5 tickets total) for anti-overselling tests.

*Lược đồ gồm 2 bảng `Events` và `Bookings` với quan hệ 1-nhiều. Hệ thống tự động seed 4 sự kiện mẫu khi bảng `Events` rỗng, trong đó có sự kiện **Workshop VIP Kiến Trúc Hệ Thống** (chỉ 5 vé) phục vụ kiểm thử chống overselling.*

## Start RabbitMQ and PostgreSQL / Khởi chạy RabbitMQ và PostgreSQL

Start both infrastructure containers via Docker Compose (ports bound to `127.0.0.1` for reliable local access on Windows) / *Khởi chạy nhanh 2 container hạ tầng qua Docker Compose*:

```powershell
docker compose up -d postgres rabbitmq
```

Local defaults:
- PostgreSQL: `127.0.0.1:5432`, database `event_ticketing`, credentials `postgres` / `postgres`
- RabbitMQ AMQP: `127.0.0.1:5672`, Management UI: `http://127.0.0.1:15672`, credentials `guest` / `guest`

For non-local deployments, override credentials through `.env` or environment variables rather than using development defaults.

*Với môi trường triển khai thực tế, cần cấu hình lại thông tin đăng nhập qua `.env` hoặc biến môi trường thay vì dùng tài khoản mặc định.*

`RabbitMqTopology.DeclareAsync` declares durable exchanges and queues on both `TicketApi` and `BookingWorker`:

- `booking.requests` (bound to `ticketing.exchange`): durable work queue for incoming booking requests / *hàng đợi chính lưu yêu cầu đặt vé*
- `booking.requests.retry` (bound to `ticketing.retry.exchange`): retry queue with 5-second TTL (`x-message-ttl = 5000`) that routes expired messages back to `ticketing.exchange` / *hàng đợi chờ thử lại (TTL 5 giây), hết hạn tự đẩy lại hàng đợi chính*
- `booking.requests.dlq` (bound to `ticketing.dlx`): dead-letter queue for malformed payloads or messages exceeding 3 retries, tagged with `x-error-reason` / *hàng đợi lỗi cho thông điệp hỏng hoặc vượt quá 3 lần thử lại, kèm header `x-error-reason`*

Transient infrastructure errors receive up to 3 retry attempts (`RabbitMq:MaxRetries = 3`, `RabbitMq:RetryDelayMs = 5000`). The worker uses `PrefetchCount = 1` and manual acknowledgment (`BasicAck`).

*Các lỗi hạ tầng tạm thời được thử lại tối đa 3 lần (`MaxRetries = 3`, `RetryDelayMs = 5000`). Worker dùng `PrefetchCount = 1` và xác nhận thủ công (`BasicAck`).*

## Run the applications / Chạy ứng dụng

### Option 1: Docker Compose (Recommended / Khuyến nghị)

Run the entire 5-container system (`postgres`, `rabbitmq`, `ticket-api`, `booking-worker`, `client-web`) from the repository root / *Chạy toàn bộ 5 container từ thư mục gốc*:

```powershell
docker compose up --build
```

Access the services / *Truy cập các dịch vụ*:
- Web client (`ClientWeb`): `http://127.0.0.1:5000`
- Ticket API (`TicketApi`): `http://127.0.0.1:5001/events`
- Health check: `http://127.0.0.1:5001/health`
- RabbitMQ Management UI: `http://127.0.0.1:15672` (`guest` / `guest`)

Stop the containers (add `-v` to wipe volumes and re-seed from scratch) / *Dừng hệ thống (thêm `-v` để xóa dữ liệu volume và seed lại từ đầu)*:

```powershell
docker compose down
```

### Option 2: Run locally with `dotnet` CLI / Chạy trực tiếp bằng `dotnet` CLI

After starting `postgres` and `rabbitmq` (`docker compose up -d postgres rabbitmq`), run the three .NET services in separate terminals from the repository root / *Sau khi bật `postgres` và `rabbitmq`, chạy 3 service trên 3 terminal riêng*:

```powershell
dotnet run --project src/TicketApi --urls http://127.0.0.1:5001
```

```powershell
dotnet run --project src/BookingWorker
```

```powershell
dotnet run --project src/ClientWeb --urls http://127.0.0.1:5000
```

In Development, OpenAPI JSON is exposed by `TicketApi` at `http://127.0.0.1:5001/openapi/v1.json`. `ClientWeb` serves the browser UI at `http://127.0.0.1:5000`, displays live remaining tickets, submits bookings, and polls `GET /bookings/{id}` every second until the status becomes `Confirmed` or `Rejected`.

*Ở chế độ Development, `TicketApi` cung cấp OpenAPI tại `http://127.0.0.1:5001/openapi/v1.json`. `ClientWeb` tại `http://127.0.0.1:5000` hiển thị số vé còn lại, gửi yêu cầu đặt vé và tự động polling `GET /bookings/{id}` mỗi giây cho tới khi đơn chuyển sang `Confirmed` hoặc `Rejected`.*

## Release build and local deployment / Build bản Release và triển khai cục bộ

Run these commands from the repository root to restore, build, and publish the three applications into separate folders / *Chạy các lệnh sau từ thư mục gốc để restore, build và publish 3 ứng dụng ra các thư mục riêng*:

```powershell
dotnet restore .\EventTicketing.slnx
dotnet build .\EventTicketing.slnx -c Release --no-restore
dotnet publish .\src\TicketApi\TicketApi.csproj -c Release -o .\publish\ticket-api
dotnet publish .\src\BookingWorker\BookingWorker.csproj -c Release -o .\publish\booking-worker
dotnet publish .\src\ClientWeb\ClientWeb.csproj -c Release -o .\publish\client-web
Test-Path .\publish\ticket-api\TicketApi.dll
Test-Path .\publish\booking-worker\BookingWorker.dll
Test-Path .\publish\client-web\ClientWeb.dll
```

Publish is framework-dependent; ensure the .NET 10 runtime is installed on the target host. Start PostgreSQL and RabbitMQ first (`docker compose up -d postgres rabbitmq`), then launch each published binary in its own terminal with matching connection strings and RabbitMQ settings.

*Bản publish phụ thuộc framework (yêu cầu cài .NET 10 runtime). Khởi động PostgreSQL và RabbitMQ trước, sau đó chạy từng ứng dụng với cùng chuỗi kết nối và cấu hình RabbitMQ.*

In the `TicketApi` terminal:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5001'
$env:ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=5432;Database=event_ticketing;Username=postgres;Password=postgres'
$env:RabbitMq__HostName = '127.0.0.1'
$env:RabbitMq__Port = '5672'
$env:RabbitMq__UserName = 'guest'
$env:RabbitMq__Password = 'guest'
dotnet .\publish\ticket-api\TicketApi.dll
```

In the `BookingWorker` terminal:

```powershell
$env:DOTNET_ENVIRONMENT = 'Production'
$env:ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=5432;Database=event_ticketing;Username=postgres;Password=postgres'
$env:RabbitMq__HostName = '127.0.0.1'
$env:RabbitMq__Port = '5672'
$env:RabbitMq__UserName = 'guest'
$env:RabbitMq__Password = 'guest'
dotnet .\publish\booking-worker\BookingWorker.dll
```

In the `ClientWeb` terminal:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5000'
$env:TicketApi__BaseUrl = 'http://127.0.0.1:5001'
dotnet .\publish\client-web\ClientWeb.dll
```

## Final demo and acceptance checks / Kịch bản demo và kiểm thử nghiệm thu

1. **Health check & event listing / Kiểm tra sức khỏe hệ thống & danh sách sự kiện:**
   Query `GET http://127.0.0.1:5001/health` (must report `Healthy` for both `postgresql` and `rabbitmq`) and `GET http://127.0.0.1:5001/events` (4 seeded events).
2. **Normal asynchronous booking / Đặt vé bất đồng bộ bình thường:**
   Submit a booking for event `11111111-1111-1111-1111-111111111111` (quantity `2`) from `ClientWeb` or `POST /bookings`. Confirm `202 Accepted` with status `Pending`, then poll `GET /bookings/{id}` until status becomes `Confirmed` and available tickets decrease by 2.
3. **Fault tolerance — stop `BookingWorker` / Khả năng chịu lỗi khi dừng `BookingWorker`:**
   - Run `docker compose stop booking-worker`.
   - Submit 2–3 bookings via `ClientWeb`. `TicketApi` still responds `202 Accepted` (`Pending`), and messages accumulate safely in RabbitMQ queue `booking.requests` (Ready).
   - Run `docker compose start booking-worker`. Confirm the worker reconnects, drains the queued messages, and transitions bookings to `Confirmed` or `Rejected`.
4. **Anti-overselling check / Kiểm thử chống bán quá số vé:**
   Select **Workshop VIP Kiến Trúc Hệ Thống** (`44444444-4444-4444-4444-444444444444`, 5 tickets). Book 3 tickets (`Confirmed`, 2 left), then book 4 tickets (`Rejected` with insufficient-ticket reason).
5. **Validation & broker failure checks / Kiểm thử dữ liệu đầu vào & lỗi RabbitMQ:**
   Test quantity `0` or `25` (`400`), unknown event ID (`404`), and stopping RabbitMQ before `POST /bookings` (`503 Service Unavailable`, with the saved booking marked `Rejected`).
6. **End-to-end correlation tracing / Truy vết `X-Correlation-Id`:**
   Run `docker compose logs -f ticket-api booking-worker` and send a booking with header `X-Correlation-Id: trace-demo-999`. Verify the same correlation ID appears in both `TicketApi` and `BookingWorker` logs.

Capture the Web UI booking flow, API responses (`api-tests.http`), RabbitMQ queue/consumer view, `BookingWorker` logs, and one rejection/fault-tolerance case for the project defense.

*Lưu lại ảnh chụp giao diện Web UI, phản hồi API (`api-tests.http`), hàng đợi RabbitMQ, log của `BookingWorker` và một kịch bản chịu lỗi/chống overselling để phục vụ bảo vệ đồ án.*

### Defense notes / Ghi chú bảo vệ đồ án

- **Asynchronous decoupling / Tách rời xử lý bất đồng bộ:** RabbitMQ decouples fast HTTP booking acceptance (`202 Accepted`) from transactional inventory deduction and buffers traffic when `BookingWorker` is offline. / *RabbitMQ tách phản hồi HTTP nhanh khỏi bước trừ vé và lưu đệm yêu cầu khi Worker tạm ngưng.*
- **Anti-overselling / Chống overselling:** `BookingWorker` uses PostgreSQL `SELECT ... FOR UPDATE` row locking on `Events`, preventing negative ticket counts even under concurrent requests or multiple worker instances. / *Khóa dòng `FOR UPDATE` trên bảng `Events` đảm bảo số vé còn lại không bao giờ âm kể cả khi có nhiều yêu cầu đồng thời.*
- **Idempotent consumer / Xử lý trùng lặp an toàn:** `BookingWorker` locks the `Bookings` row (`FOR UPDATE`) and skips records whose status is no longer `Pending`, safely handling at-least-once redeliveries without double-deducting tickets. / *Kiểm tra trạng thái `Pending` trước khi trừ vé giúp tránh trừ vé hai lần khi RabbitMQ gửi lại message.*
- **Resilience & observability / Chịu lỗi & giám sát:** Durable queues, persistent messages, manual ACK, bounded TTL retry (`booking.requests.retry`), dead-letter queue (`booking.requests.dlq`), `/health` checks, and `X-Correlation-Id` structured logging. / *Kết hợp hàng đợi bền vững, manual ACK, retry có giới hạn, DLQ, `/health` và log theo `X-Correlation-Id`.*
- **Scope boundary / Phạm vi đề tài:** Transactional outbox, authentication/authorization, and payment gateway integration are outside this project scope. / *Transactional outbox, xác thực người dùng và cổng thanh toán nằm ngoài phạm vi phiên bản hiện tại.*

## API

You can execute all requests directly in VS Code using [api-tests.http](api-tests.http) (REST Client extension) or `curl`.

*Có thể chạy trực tiếp toàn bộ API ngay trong VS Code qua file [api-tests.http](api-tests.http) (extension REST Client) hoặc bằng `curl`.*

| Method | Endpoint | Description / Mô tả |
| --- | --- | --- |
| `GET` | `/health` | Check connectivity to PostgreSQL and RabbitMQ. / *Kiểm tra trạng thái kết nối PostgreSQL và RabbitMQ.* |
| `GET` | `/events` | List all events with current `availableTickets`. / *Lấy danh sách sự kiện và số vé còn lại.* |
| `GET` | `/events/{id}` | Read details of a single event (`404` if not found). / *Xem chi tiết một sự kiện (`404` nếu không tồn tại).* |
| `POST` | `/bookings` | Submit a booking with JSON `{"eventId":"<guid>","userId":"user-01","userName":"Nguyen Van An","quantity":2}`. Returns `202 Accepted` (`Pending`). / *Tạo yêu cầu đặt vé, trả về `202 Accepted` (`Pending`).* |
| `GET` | `/bookings/{id}` | Query booking status (`Pending`, `Confirmed`, or `Rejected`) and rejection reason. / *Tra cứu trạng thái đơn đặt vé và lý do từ chối (nếu có).* |
| `GET` | `/users/{userId}/bookings` | List all bookings belonging to a user, newest first. / *Lấy toàn bộ lịch sử đặt vé của một người dùng.* |

Validation & error responses / *Mã lỗi kiểm thử*:
- `400 Bad Request`: empty `userId`/`userName`, or `quantity` outside `1..20`.
- `404 Not Found`: unknown event ID or booking ID.
- `503 Service Unavailable`: RabbitMQ is unreachable when publishing; the booking is updated to `Rejected`.

## Database model / Mô hình cơ sở dữ liệu

- **`Events`**: stores `Id`, `Name`, `Description`, `Venue`, `EventDate`, `TicketPrice`, `TotalTickets`, `AvailableTickets`, and `CreatedAt`.
- **`Bookings`**: stores `Id`, `EventId` (FK to `Events`), `UserId`, `UserName`, `Quantity`, `Status` (`Pending`, `Confirmed`, `Rejected`), `RejectionReason`, `CorrelationId`, `CreatedAt`, and `ProcessedAt`.

Normal booking state flow: `Pending` → `Confirmed` or `Rejected`. Duplicate RabbitMQ deliveries for a terminal booking (`Confirmed` or `Rejected`) are acknowledged without modifying inventory again.

*Luồng trạng thái đơn đặt vé: `Pending` → `Confirmed` hoặc `Rejected`. Các thông điệp gửi trùng cho đơn đã kết thúc sẽ được `ACK` bỏ qua mà không trừ lại vé.*

## End-to-end demo checklist / Danh sách kiểm tra demo đầu-cuối

1. Start the full stack with `docker compose up --build` (or run PostgreSQL, RabbitMQ, `TicketApi`, `BookingWorker`, and `ClientWeb` locally).
2. Verify `GET http://127.0.0.1:5001/health` returns `Healthy`.
3. Open `http://127.0.0.1:5000`, pick an event, enter user details and quantity, and submit a booking.
4. Watch `ClientWeb` poll `GET /bookings/{id}` until the booking transitions from `Pending` to `Confirmed` and available tickets update.
5. Run the test cases in [api-tests.http](api-tests.http) to verify `POST /bookings`, overselling rejection on the 5-ticket VIP event, and `GET /users/{userId}/bookings`.
6. Inspect RabbitMQ Management (`http://127.0.0.1:15672`) to verify `booking.requests`, `booking.requests.retry`, and `booking.requests.dlq`.

## Reliability scope / Phạm vi đảm bảo độ tin cậy

Bookings are persisted in PostgreSQL as `Pending` before publishing to RabbitMQ. If publishing fails, `TicketApi` marks the booking as `Rejected` and returns `503 Service Unavailable` so an unqueued booking is never reported as accepted. Because a transactional outbox is not implemented, an abrupt crash between the database commit and RabbitMQ publish would require manual recovery. On the consumer side, durable queues, manual ACK, idempotent row checks, a 5-second TTL retry queue (up to 3 attempts), and a dead-letter queue handle transient and permanent failures.

*Đơn đặt vé được lưu vào PostgreSQL (`Pending`) trước khi publish lên RabbitMQ. Nếu publish thất bại, `TicketApi` chuyển đơn sang `Rejected` và trả `503 Service Unavailable`. Do chưa triển khai transactional outbox, lỗi sập tiến trình đúng khoảng giữa lúc lưu DB và publish cần xử lý thủ công; ở phía Worker, hàng đợi bền vững, manual ACK, kiểm tra idempotent, retry queue (TTL 5s, tối đa 3 lần) và DLQ đảm bảo xử lý an toàn cả lỗi tạm thời lẫn lỗi vĩnh viễn.*

## Troubleshooting / Xử lý sự cố thường gặp

- **`503` from `POST /bookings`**: verify RabbitMQ is running and reachable (`GET /health`), and check `RabbitMq` host/port/credentials. / *Kiểm tra RabbitMQ đang chạy qua `/health` và đối chiếu cấu hình kết nối.*
- **Database connection errors / Lỗi kết nối PostgreSQL**: confirm the `postgres` container is healthy and `ConnectionStrings:DefaultConnection` matches in both `TicketApi` and `BookingWorker`.
- **Booking stays `Pending` / Đơn đứng mãi ở `Pending`**: confirm `BookingWorker` is running and connected to the same PostgreSQL database and RabbitMQ broker.
- **Message moves to `booking.requests.dlq` / Thông điệp rơi vào DLQ**: inspect the `x-error-reason` header in RabbitMQ Management UI and check `docker compose logs booking-worker`.
- **Port conflict on Windows / Trùng cổng trên Windows**: ports `5000`, `5001`, `5432`, `5672`, and `15672` are bound to `127.0.0.1`; customize them in `.env` (see `.env.example`) if another local process occupies them.
