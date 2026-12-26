# Chính sách Kiểm soát & Tắt các Công cụ Rủi ro (Risky Tools Policy)

Lim Desktop cung cấp đầy đủ bộ công cụ hỗ trợ tác vụ trên máy tính Windows, nhưng luôn đặt **quyền kiểm soát của người dùng và quản trị viên CNTT** lên hàng đầu.

## 1. Danh mục công cụ rủi ro (TẮT MẶC ĐỊNH)

Các công cụ sau luôn ở trạng thái **Tắt (Disabled)** khi cài đặt mới:

| Mã công cụ | Mô tả | Lý do xếp nhóm rủi ro |
|---|---|---|
| `shell.exec` | Chạy lệnh `cmd` / PowerShell | Có thể thay đổi cấu hình hệ thống hoặc chạy tiến trình ngoài ý muốn |
| `shell.python` | Chạy script Python tạm | Thực thi mã động cục bộ |
| `network.scan` | Quét thiết bị / cổng trong mạng nội bộ | Có thể bị hệ thống giám sát mạng (IDS/AV) cảnh báo |
| `security.remediate` | Bật/tắt tường lửa hoặc kích hoạt quét Defender | Tác động trực tiếp đến cấu hình bảo mật Windows |
| `voice.voiceprint` | Lưu đặc trưng giọng chủ cục bộ | Dữ liệu sinh trắc học cá nhân |

Ngoài ra, 3 hành vi sau bị **Cấm cứng (Hard-Denied)** trong mã nguồn và không thể bật bằng bất kỳ cấu hình nào:
- `denied.arbitrary_bypass`: chạy script tự do bỏ qua danh mục & kiểm tra quyền.
- `denied.disable_av`: tắt phần mềm diệt virus.
- `denied.unlock_windows`: mở khoá máy hoặc nhập hộ mật khẩu Windows.

## 2. Điều kiện bắt buộc khi người dùng tự bật

1. **Xác thực Windows Hello / Passkey** (`UserConsentVerifier`): mỗi lần chuyển trạng thái từ Tắt → Bật hoặc thực thi tác vụ mức `Passkey`, hệ thống bắt buộc xác minh sinh trắc học/PIN Windows.
2. **Hộp thoại cảnh báo rõ ràng**: nêu rõ phạm vi tác động, rủi ro quyền riêng tư và cách tắt nhanh.
3. **Dấu hiệu hiển thị liên tục khi đang chạy**:
   - Biểu tượng khay hệ thống (System Tray) và thanh trạng thái hiển thị huy hiệu cảnh báo (`Active Indicator`) kèm nút **Dừng ngay (Kill Switch)**, tự dừng khi khoá màn hình (`SessionLock`).
4. **Nhật ký cục bộ (Local Audit Log)**: mọi lần bật/tắt, yêu cầu xác nhận, tham số thực thi (đã che bí mật) và mã thoát đều được ghi vào `%LocalAppData%\LimDesktop\logs\audit-YYYYMMDD.jsonl`.

## 3. Cách tắt nhanh cho người dùng

- **Trong ứng dụng**: `Cài đặt` → `Công cụ cục bộ & Bảo mật` → bật nút **Chế độ An toàn (Tắt toàn bộ công cụ rủi ro)** hoặc gạt tắt từng công cụ.
- **Phím tắt khẩn cấp**: nhấn nút **Dừng ngay** trên thanh trạng thái hoặc menu chuột phải khay hệ thống → *Dừng mọi tác vụ đang chạy*.

## 4. Khoá cứng bằng Registry / Group Policy (dành cho Quản trị viên CNTT)

Quản trị viên doanh nghiệp có thể vô hiệu hoá hoàn toàn các công cụ rủi ro trên toàn bộ máy trạm qua Registry hoặc GPO (ưu tiên cao nhất — người dùng không thể ghi đè trong UI):

```text
Key: HKLM\SOFTWARE\Policies\Fizibox\LimDesktop\Tools
```

| Tên giá trị (`REG_DWORD`) | Giá trị | Tác dụng |
|---|---|---|
| `DisableAllRiskyTools` | `1` | Khoá toàn bộ 5 công cụ rủi ro nêu trên |
| `DisableShellExec` | `1` | Khoá `shell.exec` và `shell.python` |
| `DisableNetworkScan` | `1` | Khoá `network.scan` |
| `DisableSecurityRemediate` | `1` | Khoá `security.remediate` |
| `DisableVoiceprint` | `1` | Khoá `voice.voiceprint` |
| `DisableByomMode` | `1` | Chỉ cho phép kết nối Luna Copilot của tổ chức (tắt Mode B BYOM) |
| `AllowedDirectories` (`REG_MULTI_SZ`) | Danh sách đường dẫn | Giới hạn cứng thư mục AI được phép truy cập |

> Khi có khoá từ `HKLM\SOFTWARE\Policies\Fizibox\LimDesktop\Tools`, giao diện Lim Desktop hiển thị rõ nhãn **"Được quản lý bởi tổ chức"** cạnh các mục bị khoá.
