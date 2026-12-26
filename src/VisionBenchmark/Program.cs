using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using OpenCvSharp;
using PCControlApp.VisionEngine;
using PCControlApp.Models;

namespace VisionBenchmark
{
    class Program
    {
        static void Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine("================================================================================");
            Console.WriteLine("       TRẠM KIỂM ĐỊNH QUANG HỌC C# .NET 8 WPF - BÀI TEST CHỊU TẢI CÔNG NGHIỆP");
            Console.WriteLine("       Kỹ sư hệ thống: Trần Quang Đức | Computer Science UTEHY");
            Console.WriteLine("================================================================================\n");

            string currentDir = Directory.GetCurrentDirectory();
            string datasetDir = Path.Combine(currentDir, "datasets", "mvtec_metal_nut");
            if (!Directory.Exists(datasetDir))
            {
                datasetDir = @"d:\Projects\Machine-Vision\datasets\mvtec_metal_nut";
            }

            if (!Directory.Exists(datasetDir))
            {
                Console.WriteLine($"[!] LỖI: Không tìm thấy thư mục dữ liệu tại: {datasetDir}");
                return;
            }

            var inspector = new MetalNutInspector();
            var allTestImages = Directory.GetFiles(datasetDir, "*.png", SearchOption.AllDirectories).ToList();

            if (allTestImages.Count == 0)
            {
                Console.WriteLine("[!] Không tìm thấy ảnh nào trong thư mục datasets!");
                return;
            }

            Console.WriteLine($"[+] Đã tải danh sách {allTestImages.Count} ảnh mẫu thực tế từ MVTec AD.");
            Console.WriteLine("[*] BẮT ĐẦU CHƯƠNG TRÌNH TEST CHỊU TẢI (STRESS & ENDURANCE TEST):");
            Console.WriteLine("    • Số chu kỳ kiểm tra:          2.000 chu kỳ liên tục (Continuous Cycles)");
            Console.WriteLine("    • Chế độ kiểm thử:             Tối đa xung nhịp (Full Throttle / Zero Artificial Sleep)");
            Console.WriteLine("    • Mục tiêu kiểm tra:           Theo dõi bộ nhớ tiến trình, Tần suất GC, Độ trễ P95/P99\n");

            // Warm-up 1 ảnh để nạp DLL OpenCV native vào RAM trước khi đo mốc ban đầu
            using (var warmupMat = new Mat())
            {
                inspector.Inspect(allTestImages[0], 0, out var wMat);
                wMat.Dispose();
            }

            // 1. Thu thập trạng thái ban đầu sau khi nạp DLL
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            long initialRamBytes = Process.GetCurrentProcess().WorkingSet64;
            int initialGc0 = GC.CollectionCount(0);
            int initialGc1 = GC.CollectionCount(1);
            int initialGc2 = GC.CollectionCount(2);

            int totalCycles = 2000;
            var latencies = new double[totalCycles];
            var ramSnapshots = new List<(int cycle, double ramMb)>();

            var totalStopwatch = Stopwatch.StartNew();
            var cycleSw = new Stopwatch();

            int passCount = 0;
            int ngCount = 0;

            Console.WriteLine("┌─────────┬──────────────┬──────────────┬──────────────┬─────────────────────────┐");
            Console.WriteLine("│ CHU KỲ  │ RAM HIỆN TẠI │ THỜI GIAN/SP │ TỐC ĐỘ (FPS) │ TIẾN ĐỘ HOÀN THÀNH      │");
            Console.WriteLine("├─────────┼──────────────┼──────────────┼──────────────┼─────────────────────────┤");

            for (int i = 0; i < totalCycles; i++)
            {
                string img = allTestImages[i % allTestImages.Count];
                cycleSw.Restart();

                var result = inspector.Inspect(img, i + 1, out var annotatedMat);
                annotatedMat.Dispose(); // Giải phóng RAM Mat tức thì

                cycleSw.Stop();
                latencies[i] = cycleSw.Elapsed.TotalMilliseconds;

                if (result.IsOk) passCount++;
                else ngCount++;

                // Lấy mẫu RAM định kỳ mỗi 250 chu kỳ
                if ((i + 1) % 250 == 0 || i == 0)
                {
                    double currentRamMb = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
                    ramSnapshots.Add((i + 1, currentRamMb));

                    double elapsedSec = totalStopwatch.Elapsed.TotalSeconds;
                    double currentFps = (i + 1) / (elapsedSec > 0 ? elapsedSec : 1.0);
                    double progressPercent = ((i + 1) * 100.0) / totalCycles;

                    Console.WriteLine($"│ #{i + 1,5:D4}  │ {currentRamMb,9:F2} MB │ {latencies[i],9:F2} ms │ {currentFps,9:F1} fps │ [ {progressPercent,5:F1}% ]                │");
                }
            }

            totalStopwatch.Stop();
            Console.WriteLine("└─────────┴──────────────┴──────────────┴──────────────┴─────────────────────────┘\n");

            // 2. Thu thập trạng thái kết thúc
            long finalRamBytes = Process.GetCurrentProcess().WorkingSet64;
            int finalGc0 = GC.CollectionCount(0) - initialGc0;
            int finalGc1 = GC.CollectionCount(1) - initialGc1;
            int finalGc2 = GC.CollectionCount(2) - initialGc2;

            double initialRamMb = initialRamBytes / (1024.0 * 1024.0);
            double finalRamMb = finalRamBytes / (1024.0 * 1024.0);
            double ramDeltaMb = finalRamMb - initialRamMb;

            // 3. Tính toán thống kê độ trễ P50, P90, P95, P99
            Array.Sort(latencies);
            double minLat = latencies[0];
            double maxLat = latencies[totalCycles - 1];
            double avgLat = latencies.Average();
            double p50Lat = latencies[(int)(totalCycles * 0.50)];
            double p90Lat = latencies[(int)(totalCycles * 0.90)];
            double p95Lat = latencies[(int)(totalCycles * 0.95)];
            double p99Lat = latencies[(int)(totalCycles * 0.99)];

            double totalSeconds = totalStopwatch.Elapsed.TotalSeconds;
            double throughputFps = totalCycles / totalSeconds;
            double partsPerMinute = throughputFps * 60.0;

            bool withinMemoryTarget = ramDeltaMb <= 15.0;

            Console.WriteLine("================================================================================");
            Console.WriteLine("             BÁO CÁO KẾT QUẢ ĐO KIỂM CHỊU TẢI (STRESS TEST REPORT)");
            Console.WriteLine("================================================================================");
            Console.WriteLine($"  • Tổng số sản phẩm kiểm tra:           {totalCycles:N0} sản phẩm liên tục");
            Console.WriteLine($"  • Tổng thời gian thực thi:              {totalSeconds:F2} giây");
            Console.WriteLine($"  • Thông lượng đo kiểm (Throughput):     {throughputFps:F1} sản phẩm/giây ({partsPerMinute:F0} PPM)");
            Console.WriteLine("--------------------------------------------------------------------------------");
            Console.WriteLine("  [1] THỐNG KÊ QUẢN TRỊ BỘ NHỚ (RAM & LEAK CHECK):");
            Console.WriteLine($"      - RAM lúc bắt đầu (Start):         {initialRamMb:F2} MB");
            Console.WriteLine($"      - RAM lúc kết thúc (Finish):       {finalRamMb:F2} MB");
            Console.WriteLine($"      - Chênh lệch RAM (Delta):          {ramDeltaMb:+0.00;-0.00;0.00} MB");
            Console.WriteLine($"      - Mục tiêu tăng RAM tối đa 15 MB: {(withinMemoryTarget ? "ĐẠT" : "VƯỢT NGƯỠNG")}");
            Console.WriteLine("--------------------------------------------------------------------------------");
            Console.WriteLine("  [2] SỨC KHỎE BỘ THU GOM RÁC .NET (GARBAGE COLLECTOR):");
            Console.WriteLine($"      - Thu gom thế hệ 0 (Gen 0 GC):     {finalGc0} lần");
            Console.WriteLine($"      - Thu gom thế hệ 1 (Gen 1 GC):     {finalGc1} lần");
            Console.WriteLine($"      - Thu gom thế hệ 2 (Gen 2 Full GC): {finalGc2} lần");
            Console.WriteLine("--------------------------------------------------------------------------------");
            Console.WriteLine("  [3] PHÂN BỐ ĐỘ TRỄ CHU KỲ THỰC ĐỊA (CYCLE TIME LATENCY):");
            Console.WriteLine($"      - Nhanh nhất (Min):                {minLat:F2} ms");
            Console.WriteLine($"      - Trung bình (Mean):               {avgLat:F2} ms");
            Console.WriteLine($"      - Trung vị (Median / P50):         {p50Lat:F2} ms");
            Console.WriteLine($"      - 90% sản phẩm dưới (P90):         {p90Lat:F2} ms");
            Console.WriteLine($"      - 95% sản phẩm dưới (P95):         {p95Lat:F2} ms");
            Console.WriteLine($"      - 99% sản phẩm dưới (P99):         {p99Lat:F2} ms");
            Console.WriteLine($"      - Đỉnh đột biến lớn nhất (Max):    {maxLat:F2} ms");
            Console.WriteLine("--------------------------------------------------------------------------------");
            Console.WriteLine($"  [4] MỤC TIÊU P99 ≤ 35 ms: {(p99Lat <= 35.0 ? "ĐẠT" : "VƯỢT NGƯỠNG")}");
            Console.WriteLine("================================================================================\n");

            // Xuất báo cáo Markdown chi tiết vào docs/
            ExportMarkdownReport(currentDir, totalCycles, totalSeconds, throughputFps, partsPerMinute,
                initialRamMb, finalRamMb, ramDeltaMb, withinMemoryTarget, finalGc0, finalGc1, finalGc2,
                minLat, avgLat, p50Lat, p90Lat, p95Lat, p99Lat, maxLat, ramSnapshots);
        }

        static void ExportMarkdownReport(string currentDir, int totalCycles, double totalSeconds, double fps, double ppm,
            double initialRam, double finalRam, double ramDelta, bool withinMemoryTarget, int gc0, int gc1, int gc2,
            double minLat, double avgLat, double p50Lat, double p90Lat, double p95Lat, double p99Lat, double maxLat,
            List<(int cycle, double ramMb)> ramSnapshots)
        {
            static string Assessment(bool meetsTarget) => meetsTarget ? "Đạt" : "Chưa đạt";

            string docsDir = Path.Combine(currentDir, "docs");
            Directory.CreateDirectory(docsDir);
            string reportPath = Path.Combine(docsDir, "STRESS_TEST_REPORT.md");

            using var sw = new StreamWriter(reportPath, false, System.Text.Encoding.UTF8);
            sw.WriteLine("# 🏭 BÁO CÁO KIỂM THỬ CHỊU TẢI & ĐỘ BỀN CÔNG NGHIỆP (STRESS & ENDURANCE TEST)");
            sw.WriteLine();
            sw.WriteLine("> **Hệ thống:** AOI Machine Vision PC Control (.NET 8 WPF • OpenCvSharp4)");
            sw.WriteLine($"> **Kỹ sư thực hiện:** Trần Quang Đức (Khoa học Máy tính - UTEHY)");
            sw.WriteLine($"> **Thời gian kiểm thử:** {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sw.WriteLine($"> **Tập dữ liệu:** MVTec AD Metal Nut (Ảnh công nghiệp thực tế)");
            sw.WriteLine();
            sw.WriteLine("---");
            sw.WriteLine();
            sw.WriteLine("## 📊 1. THÔNG SỐ TỔNG QUAN");
            sw.WriteLine();
            sw.WriteLine("| Chỉ số kiểm định | Giá trị đo được | Mục tiêu thử nghiệm | Đánh giá |");
            sw.WriteLine("| :--- | :--- | :--- | :--- |");
            sw.WriteLine($"| **Tổng chu kỳ** | {totalCycles:N0} | ≥ 1.000 | {Assessment(totalCycles >= 1000)} |");
            sw.WriteLine($"| **Thời gian chạy** | {totalSeconds:F2} giây | — | — |");
            sw.WriteLine($"| **Thông lượng** | {fps:F1} FPS ({ppm:F0} ảnh/phút) | ≥ 1.500 ảnh/phút | {Assessment(ppm >= 1500)} |");
            sw.WriteLine($"| **Thời gian trung bình** | {avgLat:F2} ms | ≤ 25 ms | {Assessment(avgLat <= 25.0)} |");
            sw.WriteLine($"| **Độ trễ P99** | {p99Lat:F2} ms | ≤ 35 ms | {Assessment(p99Lat <= 35.0)} |");
            sw.WriteLine($"| **Mức tăng bộ nhớ tiến trình** | {ramDelta:+0.00;-0.00;0.00} MB | ≤ 15 MB | {Assessment(withinMemoryTarget)} |");
            sw.WriteLine();
            sw.WriteLine("---");
            sw.WriteLine();
            sw.WriteLine("## 🧠 2. PHÂN TÍCH QUẢN TRỊ BỘ NHỚ");
            sw.WriteLine();
            sw.WriteLine("Biến động dung lượng RAM của tiến trình qua các mốc kiểm tra:");
            sw.WriteLine();
            sw.WriteLine("| Mốc kiểm tra (Cycle) | Bộ nhớ RAM (Working Set) | Biến động so với khởi đầu |");
            sw.WriteLine("| :--- | :--- | :--- |");
            foreach (var snap in ramSnapshots)
            {
                double d = snap.ramMb - initialRam;
                sw.WriteLine($"| Chu kỳ #{snap.cycle:D4} | {snap.ramMb:F2} MB | {d:+0.00;-0.00;0.00} MB |");
            }
            sw.WriteLine();
            sw.WriteLine("> Mốc cuối bảng được lấy trong vòng lặp. Mức tăng toàn phiên dùng số đo sau khi vòng lặp kết thúc. Cần theo dõi dài hơn để đánh giá nguy cơ rò rỉ bộ nhớ.");
            sw.WriteLine();
            sw.WriteLine("---");
            sw.WriteLine();
            sw.WriteLine("## ⏱️ 3. PHÂN BỐ ĐỘ TRỄ CHU KỲ (LATENCY PERCENTILES)");
            sw.WriteLine();
            sw.WriteLine("| Phân vị độ trễ | Thời gian xử lý | Ý nghĩa thực tế trên dây chuyền |");
            sw.WriteLine("| :--- | :--- | :--- |");
            sw.WriteLine($"| **Min** | {minLat:F2} ms | Thời gian xử lý nhỏ nhất |");
            sw.WriteLine($"| **Median (P50)** | {p50Lat:F2} ms | 50% sản phẩm được phán quyết trong mức này |");
            sw.WriteLine($"| **P90** | {p90Lat:F2} ms | 90% sản phẩm hoàn tất |");
            sw.WriteLine($"| **P95** | {p95Lat:F2} ms | 95% sản phẩm hoàn tất |");
            sw.WriteLine($"| **P99** | {p99Lat:F2} ms | Phân vị 99 của độ trễ xử lý ảnh |");
            sw.WriteLine($"| **Max (Jitter)** | {maxLat:F2} ms | Thời gian xử lý lớn nhất |");
            sw.WriteLine();
            sw.WriteLine("---");
            sw.WriteLine();
            sw.WriteLine("## 4. Phạm vi đo");
            sw.WriteLine();
            sw.WriteLine("1. Chương trình lặp qua ảnh MVTec AD trên ổ đĩa. Mỗi chu kỳ đo từ lúc gọi MetalNutInspector.Inspect đến khi giải phóng ảnh kết quả.");
            sw.WriteLine($"2. Số lần thu gom bộ nhớ Gen 2 trong phiên đo là {gc2}.");
            sw.WriteLine("3. Cần đo thêm thời gian thu ảnh và truyền tín hiệu PLC để đánh giá chu kỳ toàn dây chuyền.");

            Console.WriteLine($"[+] Báo cáo kiểm thử chi tiết đã được xuất ra file: {reportPath}");
        }
    }
}
