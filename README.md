# Soléa

App Windows nhỏ gọn xem nhiệt độ, xung, hiệu năng và điện của CPU, GPU, RAM. Vào game thì tự hiện số và FPS ở góc màn hình.

![Soléa đang đo](docs/dang-do.png)

- Theo dõi CPU và nhiều GPU cùng lúc, có VRAM từng card
- Số trên game chỉnh được góc và cỡ, xuyên chuột
- Tính điện (kWh) và hiệu năng trung bình theo ngày, tuần, tháng
- Một file `.exe` duy nhất, chạy cùng Windows, nằm gọn ở khay hệ thống

| Số trên game | Tổng kết |
|---|---|
| ![Số trên game](docs/tren-game.png) | ![Tổng kết](docs/tong-ket.png) |

## Cài đặt

Tải `Solea.exe` ở [Releases](../../releases), mở lên và bấm **Yes** khi Windows hỏi quyền quản trị. Nếu app báo thiếu driver PawnIO thì bấm **Cài driver** để có nhiệt, xung và W của CPU.

Cần Windows 10/11 64-bit. Một số anti-cheat (ví dụ FACEIT) chặn PawnIO. Điện cả máy là số ước tính.

## Phím tắt

`Ctrl+Shift+F9` đổi góc · `Ctrl+Shift+F10` bật/tắt số · `Ctrl+Shift+F11` / `F12` thu nhỏ/phóng to

## Build

Linux hoặc WSL, cần `dotnet-sdk-8.0`, `mono-devel`, `curl`, `unzip`: chạy `bash build.sh`.

Dùng [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), [PresentMon](https://github.com/GameTechDev/PresentMon) và [PawnIO](https://github.com/namazso/PawnIO.Setup). Giấy phép: [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt).
