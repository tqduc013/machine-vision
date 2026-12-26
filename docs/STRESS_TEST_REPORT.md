# 🏭 BÁO CÁO KIỂM THỬ CHỊU TẢI & ĐỘ BỀN CÔNG NGHIỆP (STRESS & ENDURANCE TEST)

> **Hệ thống:** AOI Machine Vision PC Control (.NET 8 WPF • OpenCvSharp4)
> **Kỹ sư thực hiện:** Trần Quang Đức (Khoa học Máy tính - UTEHY)
> **Thời gian kiểm thử:** 2026-09-13 21:13:13
> **Tập dữ liệu:** MVTec AD Metal Nut (Ảnh công nghiệp thực tế)

---

## 📊 1. THÔNG SỐ TỔNG QUAN

| Chỉ số kiểm định | Giá trị đo được | Mục tiêu thử nghiệm | Đánh giá |
| :--- | :--- | :--- | :--- |
| **Tổng chu kỳ** | 2,000 | ≥ 1.000 | Đạt |
| **Thời gian chạy** | 61.98 giây | — | — |
| **Thông lượng** | 32.3 FPS (1936 ảnh/phút) | ≥ 1.500 ảnh/phút | Đạt |
| **Thời gian trung bình** | 30.96 ms | ≤ 25 ms | Chưa đạt |
| **Độ trễ P99** | 41.50 ms | ≤ 35 ms | Chưa đạt |
| **Mức tăng bộ nhớ tiến trình** | +21.23 MB | ≤ 15 MB | Chưa đạt |

---

## 🧠 2. PHÂN TÍCH QUẢN TRỊ BỘ NHỚ

Biến động dung lượng RAM của tiến trình qua các mốc kiểm tra:

| Mốc kiểm tra (Cycle) | Bộ nhớ RAM (Working Set) | Biến động so với khởi đầu |
| :--- | :--- | :--- |
| Chu kỳ #0001 | 38.17 MB | -0.13 MB |
| Chu kỳ #0250 | 54.44 MB | +16.14 MB |
| Chu kỳ #0500 | 60.32 MB | +22.02 MB |
| Chu kỳ #0750 | 60.78 MB | +22.48 MB |
| Chu kỳ #1000 | 59.26 MB | +20.96 MB |
| Chu kỳ #1250 | 59.62 MB | +21.32 MB |
| Chu kỳ #1500 | 59.41 MB | +21.11 MB |
| Chu kỳ #1750 | 53.76 MB | +15.46 MB |
| Chu kỳ #2000 | 59.50 MB | +21.20 MB |

> Mốc cuối bảng được lấy trong vòng lặp. Mức tăng toàn phiên dùng số đo sau khi vòng lặp kết thúc. Cần theo dõi dài hơn để đánh giá nguy cơ rò rỉ bộ nhớ.

---

## ⏱️ 3. PHÂN BỐ ĐỘ TRỄ CHU KỲ (LATENCY PERCENTILES)

| Phân vị độ trễ | Thời gian xử lý | Ý nghĩa thực tế trên dây chuyền |
| :--- | :--- | :--- |
| **Min** | 16.21 ms | Thời gian xử lý nhỏ nhất |
| **Median (P50)** | 31.29 ms | 50% sản phẩm được phán quyết trong mức này |
| **P90** | 34.81 ms | 90% sản phẩm hoàn tất |
| **P95** | 36.42 ms | 95% sản phẩm hoàn tất |
| **P99** | 41.50 ms | Phân vị 99 của độ trễ xử lý ảnh |
| **Max (Jitter)** | 72.85 ms | Thời gian xử lý lớn nhất |

---

## 4. Phạm vi đo

1. Chương trình lặp qua ảnh MVTec AD trên ổ đĩa. Mỗi chu kỳ đo từ lúc gọi MetalNutInspector.Inspect đến khi giải phóng ảnh kết quả.
2. Số lần thu gom bộ nhớ Gen 2 trong phiên đo là 1.
3. Cần đo thêm thời gian thu ảnh và truyền tín hiệu PLC để đánh giá chu kỳ toàn dây chuyền.
