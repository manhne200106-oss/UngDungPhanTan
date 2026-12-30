q# PROJECT_STATE.md

## 1. Tổng quan trạng thái dự án

- **Dự án**: BulkNotificationSystem (Hệ thống gửi thông báo hàng loạt qua email)
- **Giai đoạn hiện tại**: **P4.5 – RabbitMQ Publisher & Campaign Enqueuer**
- **Trạng thái**: **P4.5 COMPLETED & TESTED (Phase P4 hoàn thành)**
- **Ngày cập nhật**: 2026-12-30
- **Phụ trách**: Senior .NET Developer

---

## 2. Thông tin môi trường và phiên bản công nghệ

| Thành phần | Thông tin chi tiết | Phân loại nguồn gốc |
| :--- | :--- | :--- |
| **Hệ điều hành** | Ubuntu 24.04 LTS trên WSL2 (Linux x64) | Môi trường phát triển |
| **.NET SDK** | `10.0.404` (Target Framework: `net10.0`) | Lựa chọn công nghệ |
| **C# Features** | Nullable Reference Types (`enable`), Implicit Usings (`enable`) | Lựa chọn công nghệ |
| **Runtime Version** | `Microsoft.NETCore.App 10.0.15`, `Microsoft.AspNetCore.App 10.0.15` | Lựa chọn công nghệ |
| **Cơ sở dữ liệu** | PostgreSQL 16 (Docker: `bulk-notification-postgres`) với EF Core 10 | Lựa chọn kỹ thuật của nhóm |
| **CLI Tools** | `dotnet-ef` version `10.0.15` (Global Tool) | Công cụ hỗ trợ migration |
| **Message Broker** | RabbitMQ 4.4.1 (Docker: `bulk-notification-rabbitmq`) với `RabbitMQ.Client` thuần (v7.x) | Lựa chọn kỹ thuật của nhóm |
| **Email Protocol** | SMTP qua MailKit / MimeKit | Lựa chọn kỹ thuật của nhóm |
| **CSV Parser** | CsvHelper (Stream-based) | Lựa chọn kỹ thuật của nhóm |
| **Container** | Docker CLI (`bulk-notification-postgres`, `bulk-notification-rabbitmq` standalone containers) | Lựa chọn triển khai |

---

## 3. Kiến trúc Solution và các Project

### Danh sách Project trong `BulkNotificationSystem.sln`

1. **`src/Admin.Web`**
   - **Loại project**: ASP.NET Core Web App (Razor Pages) (`Microsoft.NET.Sdk.Web`, `net10.0`)
   - **Mục đích**: Giao diện web quản trị để cấu hình, theo dõi và kích hoạt các chiến dịch thông báo.
   - **Tham chiếu**: `src/Shared` (Không tham chiếu `Infrastructure`).

2. **`src/Campaign.Api`**
   - **Loại project**: ASP.NET Core Minimal API (`Microsoft.NET.Sdk.Web`, `net10.0`)
   - **Mục đích**: RESTful Minimal API xử lý tạo chiến dịch từ file CSV, nhận lệnh Start và kích hoạt Enqueuer nạp việc vào RabbitMQ.
   - **Tham chiếu**: `src/Shared`, `src/Infrastructure`.
   - **Cấu hình DB**: Đăng ký `BulkNotificationDbContext` qua `AddDbContext` + `UseNpgsql()`, đọc `ConnectionStrings:DefaultConnection`.

3. **`src/Notification.Worker`**
   - **Loại project**: .NET Worker Service (`Microsoft.NET.Sdk.Worker`, `net10.0`)
   - **Mục đích**: Dịch vụ nền tiêu thụ message từ RabbitMQ, claim task an toàn, gọi SMTP server gửi email và ghi nhận kết quả.
   - **Tham chiếu**: `src/Shared`, `src/Infrastructure`.
   - **Cấu hình DB**: Đăng ký `BulkNotificationDbContext` qua `AddDbContext` + `UseNpgsql()`, đọc `ConnectionStrings:DefaultConnection`.

4. **`src/Infrastructure`**
   - **Loại project**: C# Class Library (`Microsoft.NET.Sdk`, `net10.0`)
   - **Mục đích**: Tầng truy cập dữ liệu PostgreSQL dùng chung giữa `Campaign.Api` và `Notification.Worker`, chứa Entities (`Campaign`, `Delivery`), DbContext (`BulkNotificationDbContext`), Fluent API, Factory (`BulkNotificationDbContextFactory`) và Migrations.
   - **Tham chiếu**: `src/Shared`.
   - **Package cài đặt**:
     - `Microsoft.EntityFrameworkCore` (v10.0.15)
     - `Microsoft.EntityFrameworkCore.Design` (v10.0.15)
     - `Microsoft.EntityFrameworkCore.Relational` (v10.0.15)
     - `Npgsql.EntityFrameworkCore.PostgreSQL` (v10.0.3)

5. **`src/Shared`**
   - **Loại project**: C# Class Library (`Microsoft.NET.Sdk`, `net10.0`)
   - **Mục đích**: Chứa Message Contracts, DTOs, Enums nghiệp vụ (`CampaignStatus`, `DeliveryStatus`) và Constants dùng chung.
   - **Tham chiếu**: Không tham chiếu project nào.

6. **`tests/`**
   - **Mục đích**: Thư mục chuẩn bị sẵn dành cho các project kiểm thử tự động.

### Ma trận tham chiếu (Dependency Matrix)

| Project | Admin.Web | Campaign.Api | Notification.Worker | Infrastructure | Shared |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Admin.Web** | - | Không | Không | **Không** | **Có** |
| **Campaign.Api** | Không | - | Không | **Có** | **Có** |
| **Notification.Worker** | Không | Không | - | **Có** | **Có** |
| **Infrastructure** | Không | Không | Không | - | **Có** |
| **Shared** | Không | Không | Không | Không | - |

---

## 4. Chi tiết hiện thực P2.5 (Initial Migration & SQL Script)

### 4.1. Migration & Factory đã tạo
- **Design-Time Factory**: `src/Infrastructure/Data/BulkNotificationDbContextFactory.cs` cài đặt `IDesignTimeDbContextFactory<BulkNotificationDbContext>`, hỗ trợ nạp biến môi trường `ConnectionStrings__DefaultConnection` trước khi fallback sang chuỗi placeholder an toàn.
- **Migration Code**: `src/Infrastructure/Migrations/20261120001012_InitialCreate.cs` và `20261120001012_InitialCreate.Designer.cs`.
- **Model Snapshot**: `src/Infrastructure/Migrations/BulkNotificationDbContextModelSnapshot.cs` phản ánh đầy đủ và nhất quán toàn bộ cấu hình Fluent API.
- **SQL Script**: `database/scripts/InitialCreate.sql`.

---

## 5. Chi Tiết Thực Hiện P2.6 (PostgreSQL Docker Integration Test)

### 5.1. Thông Số Container PostgreSQL
- **Container Name:** `bulk-notification-postgres`
- **Image:** `postgres:16-alpine`
- **Port Mapping:** `5432:5432`
- **Named Volume:** `bulk_postgres_data` -> `/var/lib/postgresql/data`
- **Database:** `bulk_notification`
- **User:** `bulk_user`
- **Trạng thái:** Healthy / Accepting connections. Dữ liệu bảng và migration lịch sử được bảo toàn vẹn toàn.

### 5.2. Kết Quả Kiểm Thử Toàn Vẹn Database Thực Tế (SQL Verification)
Đã kiểm tra trực tiếp qua `psql` trong container `bulk-notification-postgres`:
1. **Lịch sử Migration:** Bảng `__EFMigrationsHistory` tồn tại, ghi nhận `20261120001012_InitialCreate` (ProductVersion `10.0.15`).
2. **Schema Bảng & Kiểu Dữ Liệu:** Đầy đủ các trường kiểu `uuid`, `varchar`, `text`, `integer`, `timestamptz`.
3. **Foreign Key `FK_deliveries_campaigns_campaign_id`:** `ON DELETE RESTRICT` hoạt động chính xác.
4. **Computed Column `normalized_email`:** Tự động sinh `lower(recipient_email::text) STORED`.
5. **Chống Trùng Email Không Phân Biệt Hoa Thường:** Chặn trùng lặp trong cùng Campaign qua unique constraint.
6. **Cho Phép Trùng Email Ở Hai Campaign Khác Nhau:** Insert thành công `INSERT 0 1`.
7. **Hệ Thống Partial Indexes:** Đầy đủ 3 partial indexes cho pending, stale recovery, retry scheduler.
8. **Ràng Buộc RESTRICT Chặn Xóa Campaign Đang Có Deliveries:** Bị từ chối chính xác bởi PostgreSQL.
9. **Dọn Dẹp Dữ Liệu Test:** Đã làm sạch toàn bộ dữ liệu mẫu sau khi xác nhận.

---

## 6. Chi Tiết Thực Hiện P2.7 (RabbitMQ Infrastructure Setup & Integration Test)

### 6.1. Thông Số Container RabbitMQ
- **Container Name:** `bulk-notification-rabbitmq`
- **Image:** `rabbitmq:4-management` (Phiên bản `4.4.1`)
- **Port Mapping:**
  - `5672:5672` (AMQP 0-9-1 & AMQP 1.0)
  - `15672:15672` (HTTP Management UI & REST API)
- **Named Volume:** `bulk_rabbitmq_data` gắn vào `/var/lib/rabbitmq`
- **Tài khoản riêng biệt cho môi trường local dev:**
  - User: `bulk_user`
  - Tags: `[administrator]`
  - Virtual Host: `/`
  - Mật khẩu: Cung cấp qua biến môi trường `RABBITMQ_DEFAULT_PASS` (không hardcode vào mã nguồn git).
- **Trạng thái:** Node `rabbit@db62fc546afb` fully booted and running; `rabbitmq-diagnostics ping` thành công.

### 6.2. Kiểm Tra Trạng Thái & Quản Trị
- **Kết nối Port:** Cả hai port `5672` và `15672` đều phản hồi thành công từ WSL / localhost (`Connection succeeded`).
- **Management UI & REST API:**
  - Truy cập `http://localhost:15672` hoạt động.
  - Endpoint `GET /api/whoami` với Basic Auth `bulk_user` xác nhận quyền `administrator`.
  - Endpoint `GET /api/overview` xác nhận RabbitMQ version `4.4.1`.
  - Endpoint `GET /api/queues` xác nhận không có hàng đợi rác tồn dư.

### 6.3. Kiểm Thử Giao Tiếp Thực Tế Bằng .NET 10 (Smoke Test)
Đã triển khai một ứng dụng Console độc lập tại thư mục tạm để smoke test giao tiếp AMQP với package `RabbitMQ.Client` version `7.1.2`:
1. **Nạp Cấu Hình:** Đọc `RABBITMQ_HOST`, `RABBITMQ_PORT`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `RABBITMQ_VHOST` từ biến môi trường.
2. **Khởi Tạo Kết Nối & Kênh:** Mở kết nối và channel bất đồng bộ qua `CreateConnectionAsync()` và `CreateChannelAsync()`.
3. **Khai Báo Hàng Đợi Bền Vững:** `QueueDeclareAsync` với `durable: true`, `exclusive: false`, `autoDelete: false`.
4. **Publish Tin Nhắn Persistent:** Tin nhắn mang `DeliveryMode = DeliveryModes.Persistent`, `MessageId`, `ContentType = "text/plain"`, publish qua `BasicPublishAsync()`.
5. **Consumer & Manual Acknowledgment:** Sử dụng `AsyncEventingBasicConsumer`, nhận tin nhắn bất đồng bộ, kiểm tra nội dung và gọi `BasicAckAsync(deliveryTag, multiple: false)`.
6. **Xác Minh Nội Dung:** Payload nhận được khớp 100% với payload đã gửi.
7. **Dọn Dẹp Hàng Đợi:** Hủy đăng ký consumer và gọi `QueueDeleteAsync()`. Hàng đợi được xóa hoàn toàn, 0 message tồn dư.
8. **Dọn Dẹp Ứng Dụng Tạm:** Thư mục project smoke test tạm thời được xóa sạch, không để lại bất kỳ thay đổi nào trong các project production (`Campaign.Api`, `Notification.Worker`, `Admin.Web`, `Infrastructure`, `Shared`).

### 6.4. Các Lệnh Quản Trị Container RabbitMQ
- **Khởi chạy mới (nếu chưa có container):**
  ```bash
  docker run -d \
    --name bulk-notification-rabbitmq \
    -p 5672:5672 \
    -p 15672:15672 \
    -v bulk_rabbitmq_data:/var/lib/rabbitmq \
    -e RABBITMQ_DEFAULT_USER=bulk_user \
    -e RABBITMQ_DEFAULT_PASS=<MAT_KHAU_DEV> \
    -e RABBITMQ_DEFAULT_VHOST=/ \
    rabbitmq:4-management
  ```
- **Khởi động container đã tồn tại:**
  ```bash
  docker start bulk-notification-rabbitmq
  ```
- **Kiểm tra trạng thái node:**
  ```bash
  docker exec bulk-notification-rabbitmq rabbitmq-diagnostics ping
  docker exec bulk-notification-rabbitmq rabbitmq-diagnostics check_running
  ```
- **Dừng container khi không sử dụng:**
  ```bash
  docker stop bulk-notification-rabbitmq
  ```

---

## 7. Giới Hạn Tuân Thủ Trong Giai Đoạn P2.7

- [x] Khởi chạy RabbitMQ bằng Docker CLI đơn lẻ (`docker run`), không tạo `docker-compose.yml`.
- [x] Không làm mất hoặc ảnh hưởng dữ liệu của PostgreSQL container hiện hữu.
- [x] Sử dụng tài khoản riêng (`bulk_user`), không dùng tài khoản `guest` từ bên ngoài container.
- [x] Không hardcode hoặc commit mật khẩu thật lên repository git.
- [x] Smoke test giao tiếp AMQP thực hiện trong project độc lập, không nhúng vào production code.
- [x] Không tạo Enqueuer, Consumer nghiệp vụ, Retry Scheduler hay gửi email SMTP.
- [x] Dừng lại đúng phạm vi P2.7, không tự ý chuyển sang P2.8 hay P3.

---

## 8. Chi Tiết Thực Hiện P3.1 & P3.2 (Shared Contracts Design & Campaign DTOs)

### 8.1. P3.1 – Thiết Kế Shared Contracts & Review
- **Tài liệu thiết kế:** `docs/design/P3.1-Shared-Contracts-Design.md` (đã qua 2 vòng review bổ sung).
- **Quyết định thiết kế đã chốt:**
  - `SendEmailNotificationCommand` dùng mô hình Thin Message (chỉ chứa `MessageId`, `DeliveryId`, `CampaignId`, `ExpectedClaimVersion`, `EnqueuedAt`), loại bỏ PII và nội dung HTML.
  - Kiểm tra `Campaign.Status <> Cancelled` đồng bộ ngay trong câu lệnh Atomic Claim trên PostgreSQL để loại bỏ TOCTOU race condition; không tuyên bố hủy tuyệt đối nếu SMTP đang gửi.
  - Thống nhất ngữ nghĩa thống kê (`PendingCount` chỉ đếm `Pending`, `RemainingCount` ở Summary, `ProgressPercentage` và `SuccessRate` cùng mẫu số `TotalRecipients`).
  - Dùng HTTP Status Code chuẩn + RFC 9457 Problem Details thay vì wrapper dư thừa.
  - `RetryCampaignFailedRequest` yêu cầu khai báo tường minh `RetryAllFailed`, không cho phép mảng rỗng ngầm retry toàn bộ.

### 8.2. P3.2 – Hiện Thực Campaign DTOs (`src/Shared/DTOs/Campaigns/`)
Đã triển khai 5 DTO thuộc namespace `Shared.DTOs.Campaigns` (không thêm package ngoài, không tham chiếu `Infrastructure`, giữ nguyên `CampaignStatus` & `DeliveryStatus`):
1. `CreateCampaignRequest` (`sealed class`): `Name`, `Subject`, `Body`, `SenderEmail`, `SenderName` kèm DataAnnotations (`Required`, `MaxLength`, `EmailAddress`). Không chứa CSV stream/IFormFile.
2. `CampaignSummaryResponse` (`sealed record`): Thông tin tóm tắt danh sách (không có `Body`), gồm `RemainingCount` và `ProgressPercentage` tính nhất quán theo P3.1.
3. `CampaignStatisticsResponse` (`sealed record`): Đầy đủ 6 biến đếm theo `DeliveryStatus` (`PendingCount`, `QueuedCount`, `SendingCount`, `RetryingCount`, `SentCount`, `FailedCount`), `TotalRecipients` và `SuccessRate`.
4. `CampaignDetailResponse` (`sealed record`): Thông tin chi tiết kèm `Body`, `ProgressPercentage` và `Statistics` (`CampaignStatisticsResponse`).
5. `RetryCampaignFailedRequest` (`sealed class : IValidatableObject`): `RetryAllFailed`, `DeliveryIds` (`MaxBatchSize = 1000`), kiểm tra validation tường minh giữa 2 chế độ và chặn `Guid.Empty`.

### 8.3. P3.3 – Hiện Thực Delivery DTOs (`src/Shared/DTOs/Deliveries/`)
Đã triển khai 2 DTO thuộc namespace `Shared.DTOs.Deliveries` (không thêm package ngoài, không tham chiếu `Infrastructure`, tái sử dụng `DeliveryStatus`):
1. `DeliveryResponse` (`sealed record`): `Id`, `CampaignId`, `RecipientEmail`, `RecipientName`, `Status`, `AttemptCount`, `MaxAttempts`, `ErrorMessage`, `CreatedAt`, `QueuedAt`, `SentAt`, `LastAttemptAt`, `NextRetryAt`, `UpdatedAt`. Loại trừ hoàn toàn `ClaimVersion`, `LeaseExpiresAt` và chi tiết khóa nội bộ.
2. `DeliveryFilterRequest` (`sealed class`): `Status` (`DeliveryStatus?`), `Search` (`string?`, `MaxLength(320)`), `Page` (mặc định `1`, `Range(1, int.MaxValue)`), `PageSize` (mặc định `50`, `Range(1, 500)`).

### 8.4. P3.4 – Hiện Thực RabbitMQ Message Contract (`src/Shared/Contracts/`)
Đã triển khai `SendEmailNotificationCommand` (`sealed record` thuộc namespace `Shared.Contracts`), không thêm package ngoài, không tham chiếu `Infrastructure`, không chứa PII (`RecipientEmail`, `RecipientName`), HTML `Body` hay SMTP credentials:
- `MessageId` (`Guid`): Định danh duy nhất của message trên RabbitMQ phục vụ tracing.
- `DeliveryId` (`Guid`): Định danh bản ghi Delivery trong PostgreSQL.
- `CampaignId` (`Guid`): Định danh Campaign cha.
- `ExpectedClaimVersion` (`int`): Fencing token kỳ vọng tại thời điểm Worker thực hiện Atomic Claim.
- `EnqueuedAt` (`DateTimeOffset`): Thời điểm nạp vào RabbitMQ.
- Đã kiểm chứng round-trip JSON serialization/deserialization bằng `System.Text.Json`, bảo toàn đầy đủ giá trị và offset của `DateTimeOffset`.

### 8.5. P3.5 – Hoàn Thiện Common Contracts (`src/Shared/Common/`) & Xác Minh Tổng Thể P3
- Đã triển khai `PagedResult<T>` (`sealed class` thuộc namespace `Shared.Common`) với `Items`, `Page`, `PageSize`, `TotalCount`, `TotalPages`, `HasPreviousPage`, `HasNextPage`, bám sát thiết kế P3.1.
- Đã xác minh độc lập toàn bộ nhóm P3.2–P3.5 bằng kiểm thử thực thi trên .NET 10 (`Validator.TryValidateObject` + `System.Text.Json` round-trip với `JsonSerializerDefaults.Web`):
  - Validation `CreateCampaignRequest`, `RetryCampaignFailedRequest` (`RetryAllFailed` tường minh, `MaxBatchSize = 1000`, chặn `Guid.Empty`), và `DeliveryFilterRequest` (`Page >= 1`, `PageSize` 1–500).
  - Công thức `RemainingCount`, `ProgressPercentage`, `SuccessRate` (bao gồm biên `TotalRecipients == 0`).
  - Bảo đảm `CampaignSummaryResponse` không lộ `Body`, `DeliveryResponse` không lộ `ClaimVersion`/`LeaseExpiresAt`, và `SendEmailNotificationCommand` không chứa PII/Body.
  - Xác nhận `PagedResult<T>` tính đúng metadata phân trang và round-trip JSON chuẩn xác.

---

## 9. Chi Tiết Thực Hiện P4.1 (Campaign.Api Design & Review Round 2)

- **Tài liệu thiết kế:** `docs/design/P4.1-Campaign-Api-Design.md` (đã cập nhật theo Review Round 2).
- **Trạng thái triển khai code:** **CHƯA TRIỂN KHAI** (chưa sửa code C#, chưa cài `CsvHelper`/`RabbitMQ.Client`, chưa viết endpoints hay background service).
- **Các quyết định đã chốt ở Review Round 2:**
  - **CSV & Tạo Campaign:** Mặc định `CampaignStatus.Ready`; header `email` (required) + `name` (optional), case-insensitive; trùng email trong CSV $\rightarrow$ **reject toàn file** (`400 Bad Request`); ngưỡng đề xuất chưa benchmark: 10 MB / 100.000 recipients / batch 1.000 dòng.
  - **Lifecycle:** `Start` sai state $\rightarrow$ `409 Conflict`; `Cancel` khi đã `Cancelled` $\rightarrow$ idempotent `200 OK`; `RetryFailed` không áp dụng cho Campaign `Cancelled` hay Delivery đang xử lý (`Sending`/`Retrying`), trả `202 Accepted` kể cả khi có 0 bản ghi `Failed`; tất cả lifecycle endpoints dùng `CampaignSummaryResponse`.
  - **Manual Retry:** Giữ nguyên `AttemptCount`, đặt `MaxAttempts = AttemptCount + 1` (hiệu chỉnh từ `GREATEST` để cấp đúng 1 lượt thử ngay cả khi lỗi permanent ở lần 1), tăng `ClaimVersion`, chuyển `Processing`/`Completed` $\rightarrow$ `Enqueuing` khi có $\ge 1$ dòng đổi về `Pending`.
  - **RabbitMQ & Enqueuer:** Khẳng định PostgreSQL transaction + RabbitMQ Publisher Confirm (timeout 5s, chưa benchmark) không tạo atomic transaction và không đảm bảo exactly-once; phân tích rõ failure window và phục hồi bằng Worker Atomic Claim (`READ COMMITTED` + `claim_version`); Transactional Outbox chỉ xét như alternative, không triển khai.
  - **Cancellation Semantics:** Làm rõ trạng thái `Pending`, `Queued`, `Sending`/`Retrying`, `Sent` và hành vi Enqueuer/Worker mà không giả định thu hồi được message đã nạp RabbitMQ hoặc email đã gửi SMTP.

---

## 10. Chi Tiết Thực Hiện P4.2 (Core Setup & Read Endpoints)

### 10.1. Các Thành Phần Đã Triển Khai Trong `src/Campaign.Api/`
- **`Program.cs`**: Đăng ký `AddValidation()`, `AddProblemDetails()`, `AddExceptionHandler<GlobalExceptionHandler>()`, `AddScoped<ICampaignService, CampaignService>()`, `UseExceptionHandler()`, `UseStatusCodePages()`, `MapCampaignEndpoints()`, thêm `public partial class Program;` phục vụ kiểm thử `WebApplicationFactory`.
- **`Infrastructure/GlobalExceptionHandler.cs`**: Ánh xạ ngoại lệ sang chuẩn RFC 9457 (`ResourceNotFoundException -> 404`, `CampaignStateConflictException / UniqueViolation -> 409`, `BadHttpRequestException -> 400/413`, `NpgsqlException/TimeoutException -> 503`, `OperationCanceledException (RequestAborted) -> 499`, lỗi không lường trước `-> 500` ẩn chi tiết nội bộ kèm `traceId`).
- **`Services/ICampaignService.cs` & `CampaignService.cs`**: Truy vấn `AsNoTracking()`, tổng hợp `GROUP BY status` (không N+1, không load bảng vào RAM), escaping `ILike` wildcard (`\`, `%`, `_`), deterministic ordering (`CreatedAt DESC, Id ASC` cho Campaigns; `CreatedAt ASC, Id ASC` cho Deliveries).
- **`Endpoints/CampaignEndpoints.cs`**:
  - `GET /api/campaigns`: Phân trang (`page`, `pageSize` 1–100), lọc `status`/`search`, trả `PagedResult<CampaignSummaryResponse>` (không chứa `Body`).
  - `GET /api/campaigns/{id:guid}`: Trả `CampaignDetailResponse` (chứa `Body`, `ProgressPercentage`, `CampaignStatisticsResponse` đủ 6 trạng thái và `SuccessRate`).
  - `GET /api/campaigns/{id:guid}/deliveries`: Validate `DeliveryFilterRequest` (`page >= 1`, `pageSize` 1–500, `search <= 320`), trả `PagedResult<DeliveryResponse>` (ẩn `ClaimVersion`, `LeaseExpiresAt`, `NormalizedEmail`).

### 10.2. Kiểm Thử Đã Thực Hiện
- **`tests/Campaign.Api.Tests`** (`10/10 Passed`): Kiểm thử fail-fast connection string, `.NET 10 AddValidation()` / `DeliveryFilterRequest` validation trả `400 application/problem+json`, và `GlobalExceptionHandler` mapping (`404`, `409`, `503`, `500`, `499`).
- **`tests/Campaign.Api.IntegrationTests`** (`6/6 Passed` trên PostgreSQL 16 thật): Kiểm thử các endpoint GET trong transaction rollback độc lập (không để lại dữ liệu trong DB `bulk_notification`), xác minh empty result, filter/pagination/ordering, escape ký tự `%`, thống kê 6 trạng thái, `404 ProblemDetails`, ẩn `Body` và ẩn `ClaimVersion`/`LeaseExpiresAt`.

### 10.3. Phần Chưa Hoàn Thành (Ngoài Phạm Vi P4.2)
- `POST /api/campaigns/{id}/start`, `/cancel`, `/retry-failed` (P4.4).
- `IRabbitMqPublisher` (`RabbitMQ.Client`) & `CampaignEnqueuerHostedService` (P4.5).

---

## 11. Chi Tiết Thực Hiện P4.3 (CSV Streaming Processor & Create Campaign)

### 11.1. Các Thành Phần Đã Triển Khai (Chưa Commit/Push)
- **`Configuration/CsvUploadOptions.cs`**: Strongly-typed options bind từ section `CsvUpload`, validate lúc khởi động bằng DataAnnotations + `IValidatableObject` (`ValidateDataAnnotations().ValidateOnStart()`).
- **`Exceptions/CsvValidationException.cs`**: Ngoại lệ chuyên biệt cho lỗi CSV validation, được `GlobalExceptionHandler` ánh xạ sang HTTP `400 Bad Request` (`HttpValidationProblemDetails`, `errorCode = "CSV_VALIDATION_FAILED"`).
- **`Services/ICsvRecipientParser.cs` & `CsvRecipientParser.cs`**: Bộ đọc CSV streaming sử dụng `CsvHelper 34.1.0`, hỗ trợ UTF-8 BOM, quoted comma/newline, bỏ qua dòng trống, header `email` bắt buộc / `name` tùy chọn (case-insensitive, trim), kiểm tra định dạng email ASCII, phát hiện trùng email không phân biệt hoa/thường (reject toàn file), kiểm tra thiếu/thừa field, dừng ngay khi malformed quote/unclosed quote, giới hạn lỗi validation, batch callback và truyền `CancellationToken`.
- **`Services/ICampaignService.cs` & `CampaignService.cs` (`CreateCampaignAsync`)**:
  - Mở **một PostgreSQL transaction duy nhất** trước khi tạo `Campaign` (`Status = Ready`, `TotalRecipients = 0`) và trước khi gọi `ParseAsync`.
  - Lưu từng batch `Delivery` (`Status = Pending`, `AttemptCount = 0`, `MaxAttempts = 3`, `ClaimVersion = 0`) theo `InsertBatchSize` kèm `SaveChangesAsync` và `ChangeTracker.Clear()`.
  - Chỉ cập nhật `TotalRecipients` (`ExecuteUpdateAsync`) và `CommitAsync` khi toàn bộ CSV hợp lệ; rollback an toàn bằng `CancellationToken.None` khi có lỗi validation, duplicate email, vượt giới hạn recipient, lỗi DB hoặc cancellation.
- **`Program.cs`**: Cấu hình `FormOptions.MultipartBodyLengthLimit` theo `CsvUploadOptions`, đăng ký `ICsvRecipientParser` (`AddSingleton`).
- **`Endpoints/CampaignEndpoints.cs`**: Triển khai `POST /api/campaigns` nhận `multipart/form-data`, kiểm tra metadata (`CreateCampaignRequest`), file CSV (tồn tại, không rỗng, đuôi `.csv`, giới hạn kích thước file và multipart limit → `413 Payload Too Large`), trả `201 Created` với `CampaignSummaryResponse`.

### 11.2. Cấu Hình Giới Hạn Ban Đầu *(Chưa Benchmark Tải)*
- `MaxFileSizeBytes`: **10 MB** (`10,485,760` bytes)
- `MultipartBodyLengthLimit`: **12 MB** (`12,582,912` bytes)
- `MaxRecipients`: **100,000**
- `InsertBatchSize`: **1,000**
- `MaxValidationErrors`: **50**
- `CommandTimeoutSeconds`: **30s**
- `ProcessingTimeoutSeconds`: **120s**

### 11.3. Kết Quả Kiểm Thử Đã Xác Minh
- **PostgreSQL Integration Tests (`tests/Campaign.Api.IntegrationTests`)**: **13/13 PASS** (bao gồm 6 GET tests + 7 CREATE/rollback tests).
- **Tổng hợp lần chạy test gần nhất (Unit/API + PostgreSQL Integration)**: **67/67 PASS**.
- **`git diff --check`**: **PASS**.
- **Trạng thái Git**: Chưa commit, chưa push.

---

## 12. Chi Tiết Thực Hiện P4.4 (Campaign Lifecycle Commands)

### 12.1. Các Thành Phần Đã Triển Khai (Chưa Commit/Push)
- **`Services/ICampaignService.cs` & `CampaignService.cs`**:
  - `StartCampaignAsync`: Mở PostgreSQL transaction, chạy atomic conditional `ExecuteUpdateAsync` (`WHERE id = @id AND status = Ready`), gán `Status = Enqueuing`, `StartedAt = UtcNow`; phân biệt `404 CAMPAIGN_NOT_FOUND` vs `409 INVALID_CAMPAIGN_STATE`; đọc `CampaignSummaryResponse` qua helper `BuildCampaignSummaryAsync` trong cùng transaction trước khi commit.
  - `CancelCampaignAsync`: Mở PostgreSQL transaction, chạy atomic conditional `ExecuteUpdateAsync` (`Draft/Ready/Enqueuing/Processing -> Cancelled`, `CompletedAt = UtcNow`); không bulk update `deliveries`; `Completed -> 409 CAMPAIGN_ALREADY_COMPLETED`; đã `Cancelled` trả idempotent `200 OK` giữ nguyên `CompletedAt`.
  - `RetryFailedDeliveriesAsync`: Mở PostgreSQL transaction, khóa dòng `campaigns` bằng `SELECT * FROM campaigns WHERE id = @id FOR UPDATE`; cấm `Cancelled` (`409 CAMPAIGN_CANCELLED`) và `Draft`/`Ready` (`409 INVALID_CAMPAIGN_STATE`); dùng `.Distinct().ToArray()` cho `DeliveryIds`; cập nhật duy nhất `status = Failed` (`Status = Pending`, giữ `AttemptCount`, `MaxAttempts = AttemptCount + 1`, `ClaimVersion = ClaimVersion + 1`, xóa `NextRetryAt`/`LeaseExpiresAt`/`ErrorMessage`, cập nhật `UpdatedAt`); chỉ chuyển `Processing`/`Completed -> Enqueuing` và xóa `CompletedAt` khi `retriedCount > 0`.
  - `BuildCampaignSummaryAsync`: Helper dùng chung xây dựng `CampaignSummaryResponse` kèm `SentCount`/`FailedCount`/`RemainingCount`/`ProgressPercentage`.
- **`Endpoints/CampaignEndpoints.cs`**:
  - `POST /api/campaigns/{id:guid}/start` → `202 Accepted` (`CampaignSummaryResponse`).
  - `POST /api/campaigns/{id:guid}/cancel` → `200 OK` (`CampaignSummaryResponse`).
  - `POST /api/campaigns/{id:guid}/retry-failed` → validate `RetryCampaignFailedRequest` bằng `ValidateObject`, trả `202 Accepted` (`CampaignSummaryResponse`).

### 12.2. Kết Quả Kiểm Thử Thực Tế
- **`dotnet build BulkNotificationSystem.sln --no-restore`**: **PASS** (`0 Warning(s)`, `0 Error(s)`).
- **`tests/Campaign.Api.Tests`**: **57/57 PASS** (`0 Failed`, `0 Skipped`).
- **`tests/Campaign.Api.IntegrationTests`**: **33/33 PASS** (`0 Failed`, `0 Skipped`) trên PostgreSQL `bulk_notification_test` (gồm cả `CampaignLifecycleEndpointsPostgresIntegrationTests.cs`).
- **`git diff --check`**: **PASS**.
- **Trạng thái Git**: Đã commit và push trên nhánh `main` (`feat(campaign-api): add campaign lifecycle commands`).

---

## 13. Chi Tiết Thực Hiện P4.5 (RabbitMQ Publisher & Campaign Enqueuer)

### 13.1. Các Thành Phần Đã Triển Khai
- **Package**: `RabbitMQ.Client` v7.1.2 trong `src/Campaign.Api` và `tests/Campaign.Api.IntegrationTests`.
- **Configuration**:
  - `src/Campaign.Api/Configuration/RabbitMqOptions.cs` (section `RabbitMq`, `PublishConfirmTimeoutSeconds = 5`).
  - `src/Campaign.Api/Configuration/EnqueuerOptions.cs` (section `Enqueuer`, `BatchSize = 500`, `PollIntervalMs = 1000`, `CommandTimeoutSeconds = 30`, `ErrorBackoffMs = 3000`).
- **Publisher**:
  - `src/Campaign.Api/Services/IRabbitMqPublisher.cs` & `RabbitMqPublisher.cs`: Sử dụng `RabbitMQ.Client` 7.x async API với Publisher Confirms (`publisherConfirmationsEnabled: true`, `publisherConfirmationTrackingEnabled: true`), timeout confirm 5 giây, `SemaphoreSlim` bảo vệ connection/channel, persistent JSON message `SendEmailNotificationCommand` (không PII, không Body, không credentials), tự reset channel/connection khi lỗi hoặc timeout.
- **Campaign Enqueuer**:
  - `src/Campaign.Api/Services/CampaignEnqueuerHostedService.cs`: Theo dõi campaign `Enqueuing`, lấy batch `Pending` bằng `FOR UPDATE OF d SKIP LOCKED`, publish `SendEmailNotificationCommand`, cập nhật `Pending -> Queued` trong cùng PostgreSQL transaction; rollback an toàn nếu publish lỗi/timeout/cancellation; chỉ chuyển `Enqueuing -> Processing` bằng câu lệnh có điều kiện `NOT EXISTS (Pending)`; lỗi một campaign không làm dừng `BackgroundService`.
- **DI & Config**: Đăng ký options (`ValidateDataAnnotations().ValidateOnStart()`), `AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>()`, `AddHostedService<CampaignEnqueuerHostedService>()` trong `Program.cs` và cấu hình mặc định trong `appsettings.json` (không chứa password).

### 13.2. Giới Hạn Consistency
- PostgreSQL và RabbitMQ không tạo giao dịch phân tán nguyên tử (không exactly-once). Nếu process dừng sau khi broker ACK nhưng trước khi PostgreSQL commit `Queued`, hệ thống phục hồi ở Worker dựa trên Atomic Claim (`READ COMMITTED`) và `claim_version`.
- Không triển khai Transactional Outbox trong P4.5.

### 13.3. Kết Quả Kiểm Thử Thực Tế
- **`dotnet build BulkNotificationSystem.sln --no-restore`**: **PASS** (`0 Warning(s)`, `0 Error(s)`).
- **`tests/Campaign.Api.Tests`**: **64/64 PASS** (`0 Failed`, `0 Skipped`).
- **`tests/Campaign.Api.IntegrationTests`**: **37/37 PASS** (`0 Failed`, `0 Skipped`) trên PostgreSQL `bulk_notification_test` và RabbitMQ `bulk-notification-rabbitmq` (gồm `CampaignEnqueuerIntegrationTests.cs`).
- **`git diff --check`**: **PASS**.

---

## 14. Kế Hoạch Công Việc Tiếp Theo (Roadmap)

1. **P5 – Notification.Worker Implementation** *(Công việc tiếp theo)*:
   - RabbitMQ Consumer, Atomic Claim (`claim_version`), Lease, SMTP Client và Stale Recovery Job.
2. **P6 – Admin.Web Implementation**:
   - Giao diện Razor Pages quản lý chiến dịch và thống kê.
3. **P7 – Containerization & CI/CD**:
   - Dockerfile, `docker-compose.yml` (Postgres, RabbitMQ, Mailpit)
