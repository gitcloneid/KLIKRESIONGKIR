using KLIKRESIONGKIR.Services;

namespace KLIKRESIONGKIR
{
    /// <summary>
    /// Utility untuk manage duplicate data dalam database
    /// </summary>
    public class DuplicationManager
    {
        private readonly DatabaseService _databaseService;

        public DuplicationManager(string connectionString)
        {
            _databaseService = new DatabaseService(connectionString);
        }

        /// <summary>
        /// Run analisis lengkap duplicate data
        /// </summary>
        public async Task RunDuplicationAnalysisAsync()
        {
            Console.WriteLine("🔍 === ANALISIS DUPLICATE DATA ONGKIR ===\n");

            // 1. Show statistik database
            await ShowDataStatisticsAsync();

            // 2. Find dan show duplicate data
            await ShowDuplicateDataAsync();

            // 3. Prompt user untuk cleanup
            await PromptCleanupAsync();
        }

        private async Task ShowDataStatisticsAsync()
        {
            Console.WriteLine("📊 DATABASE STATISTICS:");
            Console.WriteLine("=" + new string('=', 50));

            var stats = await _databaseService.GetDataOngkirStatsAsync();
            if (stats != null)
            {
                dynamic s = stats;
                Console.WriteLine($"📁 Total Records: {s.TotalRecords:N0}");
                Console.WriteLine($"🛣️  Unique Routes: {s.UniqueRoutes:N0}");
                Console.WriteLine($"🚚 Unique Services: {s.UniqueServices:N0}");
                Console.WriteLine($"⚖️  Unique Weights: {s.UniqueWeights:N0}");
                
                if (s.LatestRecord != null)
                {
                    Console.WriteLine($"📅 Record Terbaru: {((DateTime)s.LatestRecord):yyyy-MM-dd HH:mm:ss}");
                }
                if (s.OldestRecord != null)
                {
                    Console.WriteLine($"📅 Record Terlama: {((DateTime)s.OldestRecord):yyyy-MM-dd HH:mm:ss}");
                }

                // Calculate potential duplicates
                int potentialDuplicates = s.TotalRecords - s.UniqueRoutes;
                if (potentialDuplicates > 0)
                {
                    Console.WriteLine($"⚠️  Potential Duplicates: {potentialDuplicates:N0} records");
                    double duplicatePercentage = ((double)potentialDuplicates / s.TotalRecords) * 100;
                    Console.WriteLine($"📈 Duplicate Ratio: {duplicatePercentage:F1}%");
                }
                else
                {
                    Console.WriteLine("✅ Tidak ada duplicate terdeteksi!");
                }
            }
            Console.WriteLine();
        }

        private async Task ShowDuplicateDataAsync()
        {
            Console.WriteLine("🔍 DUPLICATE DATA ANALYSIS:");
            Console.WriteLine("=" + new string('=', 50));

            var duplicates = await _databaseService.FindDuplicateDataAsync(20);
            
            if (duplicates.Count == 0)
            {
                Console.WriteLine("✅ Tidak ada duplicate data ditemukan!");
                return;
            }

            Console.WriteLine($"❌ Found {duplicates.Count} duplicate groups:\n");

            int index = 1;
            foreach (dynamic duplicate in duplicates)
            {
                Console.WriteLine($"[{index}] Duplicate Group:");
                Console.WriteLine($"    Origin: Kabkota={duplicate.AsalKabkota}, Kec={duplicate.AsalKecamatan}");
                Console.WriteLine($"    Destination: Kabkota={duplicate.TujuanKabkota}, Kec={duplicate.TujuanKecamatan}");
                Console.WriteLine($"    Weight: {duplicate.Berat}kg, Service ID: {duplicate.IdLayanan}");
                Console.WriteLine($"    Duplicate Count: {duplicate.DuplicateCount}");
                
                var prices = ((string)duplicate.Prices).Split(',');
                var timestamps = ((string)duplicate.Timestamps).Split(',');
                
                Console.WriteLine($"    Records:");
                for (int i = 0; i < Math.Min(prices.Length, 3); i++)
                {
                    Console.WriteLine($"      - Rp{Convert.ToInt32(prices[i]):N0} ({timestamps[i]})");
                }
                if (prices.Length > 3)
                {
                    Console.WriteLine($"      ... dan {prices.Length - 3} record lainnya");
                }
                
                Console.WriteLine();
                index++;

                if (index > 10) break; // Limit tampilan ke 10 group pertama
            }

            if (duplicates.Count > 10)
            {
                Console.WriteLine($"... dan {duplicates.Count - 10} duplicate group lainnya.");
            }
        }

        private async Task PromptCleanupAsync()
        {
            Console.WriteLine("\n🧹 CLEANUP OPTIONS:");
            Console.WriteLine("=" + new string('=', 50));
            Console.WriteLine("1. Dry Run - Preview data yang akan dihapus (tanpa menghapus)");
            Console.WriteLine("2. Clean Up - Delete duplicate data (HATI-HATI!)");
            Console.WriteLine("3. Skip - Skip cleanup process");
            Console.WriteLine();

            while (true)
            {
                Console.Write("Pilih option (1/2/3): ");
                var choice = Console.ReadLine()?.Trim();

                switch (choice)
                {
                    case "1":
                        Console.WriteLine("\n🔍 Running DRY RUN...");
                        var dryRunCount = await _databaseService.CleanDuplicateDataAsync(dryRun: true);
                        Console.WriteLine($"\n✅ DRY RUN complete. {dryRunCount} duplicate records akan dihapus jika dijalankan.");
                        return;

                    case "2":
                        Console.WriteLine("\n⚠️  WARNING: Ini akan delete duplicate data secara permanent!");
                        Console.Write("Ketik 'YA' untuk confirm: ");
                        var confirmation = Console.ReadLine()?.Trim().ToUpper();
                        
                        if (confirmation == "YA")
                        {
                            Console.WriteLine("\n🗑️  Deleting duplicate data...");
                            var cleanedCount = await _databaseService.CleanDuplicateDataAsync(dryRun: false);
                            Console.WriteLine($"\n✅ Cleanup complete! {cleanedCount} duplicate records berhasil dihapus.");
                        }
                        else
                        {
                            Console.WriteLine("❌ Cleanup cancelled.");
                        }
                        return;

                    case "3":
                        Console.WriteLine("⏭️  Cleanup skipped.");
                        return;

                    default:
                        Console.WriteLine("❌ Invalid option. Silakan pilih 1, 2, atau 3.");
                        continue;
                }
            }
        }

        /// <summary>
        /// Get prevent duplication mode dari environment variable
        /// </summary>
        public static bool GetPreventDuplicationMode()
        {
            var envVar = Environment.GetEnvironmentVariable("PREVENT_DUPLICATION");
            return envVar?.ToLower() == "true" || envVar == "1";
        }

        /// <summary>
        /// Get auto update mode jika data berubah
        /// </summary>
        public static bool GetAutoUpdateMode()
        {
            var envVar = Environment.GetEnvironmentVariable("AUTO_UPDATE_EXISTING");
            return envVar?.ToLower() == "true" || envVar == "1";
        }
    }

}
