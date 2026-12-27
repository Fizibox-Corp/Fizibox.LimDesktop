namespace Lim.Desktop.Tools.Catalog;

public enum ToolPermissionLevel
{
    Auto,
    Ask,
    Passkey,
    Denied
}

public enum ToolRiskTier
{
    Standard,
    Risky,
    HardDenied
}

public sealed record ToolDescriptor(
    string Id,
    string Category,
    string DisplayNameVi,
    string DescriptionVi,
    ToolPermissionLevel DefaultPermission,
    ToolRiskTier RiskTier,
    bool RequiresVisibleIndicator = false,
    bool AllowWhileLocked = false);

public static class LimToolCatalog
{
    public static IReadOnlyList<ToolDescriptor> All { get; } =
    [
        // Files (4)
        new("file.read", "Tệp", "Đọc & liệt kê tệp", "Đọc và tìm kiếm trong thư mục được cấp phép + thư mục làm việc", ToolPermissionLevel.Auto, ToolRiskTier.Standard, AllowWhileLocked: true),
        new("file.write", "Tệp", "Tạo & sửa tệp", "Ghi tệp trong phạm vi cho phép (tự sao lưu bản cũ .bak)", ToolPermissionLevel.Ask, ToolRiskTier.Standard),
        new("file.delete", "Tệp", "Xoá tệp vào thùng rác", "Đưa tệp vào Recycle Bin (không xoá vĩnh viễn)", ToolPermissionLevel.Passkey, ToolRiskTier.Standard),
        new("file.upload", "Tệp", "Tải tệp đính kèm", "Tải tệp trong phạm vi cho phép lên cuộc trò chuyện", ToolPermissionLevel.Auto, ToolRiskTier.Standard),

        // Commands (3)
        new("shell.exec", "Lệnh", "Chạy cmd / PowerShell", "Thực thi lệnh shell cục bộ có giới hạn thời gian", ToolPermissionLevel.Passkey, ToolRiskTier.Risky, RequiresVisibleIndicator: true),
        new("shell.python", "Lệnh", "Chạy mã Python", "Thực thi script Python tạm trong thư mục làm việc", ToolPermissionLevel.Passkey, ToolRiskTier.Risky, RequiresVisibleIndicator: true),
        new("app.launch", "Lệnh", "Mở ứng dụng / trang web", "Khởi chạy ứng dụng hoặc mở liên kết trình duyệt", ToolPermissionLevel.Auto, ToolRiskTier.Standard),

        // Devices (4)
        new("device.screenshot", "Thiết bị", "Chụp màn hình", "Chụp toàn màn hình hoặc vùng chọn gửi cho AI", ToolPermissionLevel.Auto, ToolRiskTier.Standard),
        new("device.mic", "Thiết bị", "Micro & Giọng nói", "Thu âm nói chuyện với AI hoặc nghe từ đánh thức", ToolPermissionLevel.Auto, ToolRiskTier.Standard, RequiresVisibleIndicator: true),
        new("device.camera", "Thiết bị", "Camera", "Chụp ảnh từ camera để phân tích", ToolPermissionLevel.Auto, ToolRiskTier.Standard, RequiresVisibleIndicator: true),
        new("device.hand_gesture", "Thiết bị", "Cử chỉ bàn tay", "Điều khiển cử chỉ hai bàn tay qua camera", ToolPermissionLevel.Ask, ToolRiskTier.Standard, RequiresVisibleIndicator: true),

        // Voice biometric (1)
        new("voice.voiceprint", "Giọng nói", "Nhận diện giọng chủ", "Lưu đặc trưng giọng chủ cục bộ để xác thực wake-word", ToolPermissionLevel.Passkey, ToolRiskTier.Risky),

        // Network & System (4)
        new("network.ports", "Mạng", "Xem cổng lắng nghe", "Xem các kết nối và cổng đang mở trên máy cục bộ", ToolPermissionLevel.Auto, ToolRiskTier.Standard, AllowWhileLocked: true),
        new("network.scan", "Mạng", "Quét mạng nội bộ", "Phát hiện thiết bị và dịch vụ trong mạng LAN", ToolPermissionLevel.Passkey, ToolRiskTier.Risky, RequiresVisibleIndicator: true),
        new("system.resources", "Hệ thống", "Đọc tài nguyên máy", "Đọc CPU, RAM, ổ đĩa và danh sách tiến trình", ToolPermissionLevel.Auto, ToolRiskTier.Standard, AllowWhileLocked: true),
        new("system.kill_process", "Hệ thống", "Đóng tiến trình", "Kết thúc một tiến trình đang chạy theo xác nhận", ToolPermissionLevel.Ask, ToolRiskTier.Standard),

        // Security (2)
        new("security.status", "An ninh", "Đọc trạng thái bảo mật", "Kiểm tra Windows Update, tường lửa và Defender", ToolPermissionLevel.Auto, ToolRiskTier.Standard, AllowWhileLocked: true),
        new("security.remediate", "An ninh", "Bật bảo vệ / quét Defender", "Bật lại tường lửa hoặc kích hoạt quét Windows Defender", ToolPermissionLevel.Passkey, ToolRiskTier.Risky, RequiresVisibleIndicator: true),

        // Computer Use (openSkydive-style UI Automation + SendInput) (6)
        new("computer.observe", "Điều khiển", "Quan sát giao diện màn hình", "Đọc danh sách cửa sổ & cây phần tử UI có đánh số (#1..#80) kèm toạ độ", ToolPermissionLevel.Auto, ToolRiskTier.Standard),
        new("computer.focus_window", "Điều khiển", "Chuyển cửa sổ ứng dụng", "Đưa một cửa sổ đang mở lên tiêu điểm trước khi thao tác", ToolPermissionLevel.Auto, ToolRiskTier.Standard, RequiresVisibleIndicator: true),
        new("computer.click", "Điều khiển", "Nhấp chuột vào phần tử UI", "Click / double-click / chuột phải theo #id phần tử hoặc toạ độ (x, y)", ToolPermissionLevel.Ask, ToolRiskTier.Standard, RequiresVisibleIndicator: true),
        new("computer.type", "Điều khiển", "Gõ văn bản vào ứng dụng", "Gõ văn bản tiếng Việt/Anh Unicode vào ô đang chọn", ToolPermissionLevel.Ask, ToolRiskTier.Standard, RequiresVisibleIndicator: true),
        new("computer.hotkey", "Điều khiển", "Nhấn tổ hợp phím", "Gửi tổ hợp phím tắt (Ctrl+C, Ctrl+V, Enter, Alt+F4…)", ToolPermissionLevel.Ask, ToolRiskTier.Standard, RequiresVisibleIndicator: true),
        new("computer.scroll", "Điều khiển", "Cuộn chuột", "Cuộn lên hoặc xuống tại vị trí màn hình chỉ định", ToolPermissionLevel.Auto, ToolRiskTier.Standard, RequiresVisibleIndicator: true),

        // Tasks, Reminders & Calendar (4)
        new("todo.list", "Công việc", "Xem việc & nhắc hẹn", "Liệt kê danh sách việc cần làm và nhắc hẹn đang chờ", ToolPermissionLevel.Auto, ToolRiskTier.Standard, AllowWhileLocked: true),
        new("todo.add", "Công việc", "Thêm việc / đặt nhắc hẹn", "Tạo việc cần làm mới hoặc đặt nhắc hẹn theo ngày giờ cục bộ", ToolPermissionLevel.Auto, ToolRiskTier.Standard),
        new("todo.complete", "Công việc", "Hoàn thành việc cần làm", "Đánh dấu hoàn thành một việc cần làm theo mã hoặc từ khoá", ToolPermissionLevel.Auto, ToolRiskTier.Standard),
        new("calendar.today", "Công việc", "Xem lịch họp (.ics)", "Xem các cuộc họp hôm nay và sắp tới từ lịch .ics đã đồng bộ", ToolPermissionLevel.Auto, ToolRiskTier.Standard, AllowWhileLocked: true),

        // Media (1)
        new("media.download", "Tiện ích", "Tải Video / Tách MP3", "Tải video/âm thanh để xem offline, tách MP3, tạo phụ đề .srt (chỉ tải nội dung bạn có quyền sử dụng)", ToolPermissionLevel.Ask, ToolRiskTier.Standard, RequiresVisibleIndicator: true),
        new("docs.search", "Tệp tin", "Tìm kiếm tài liệu (FTS5)", "Tìm siêu tốc theo tên tệp và nội dung bên trong (PDF, Word, Excel, PowerPoint, Text) trong các thư mục được phép", ToolPermissionLevel.Auto, ToolRiskTier.Standard, AllowWhileLocked: false),

        // Hard-Denied (3)
        new("denied.arbitrary_bypass", "Cấm", "Chạy mã bỏ qua kiểm duyệt", "Bị cấm cứng: thực thi lệnh tự do không qua danh mục", ToolPermissionLevel.Denied, ToolRiskTier.HardDenied),
        new("denied.disable_av", "Cấm", "Tắt diệt virus", "Bị cấm cứng: tắt phần mềm bảo vệ hoặc Windows Defender", ToolPermissionLevel.Denied, ToolRiskTier.HardDenied),
        new("denied.unlock_windows", "Cấm", "Mở khoá Windows", "Bị cấm cứng: mở khoá máy hoặc nhập hộ mật khẩu Windows", ToolPermissionLevel.Denied, ToolRiskTier.HardDenied)
    ];

    public static ToolDescriptor? Find(string toolId) =>
        All.FirstOrDefault(t => string.Equals(t.Id, toolId, StringComparison.OrdinalIgnoreCase));
}
