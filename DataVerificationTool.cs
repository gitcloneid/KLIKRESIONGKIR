using KLIKRESIONGKIR.Services;
using MySql.Data.MySqlClient;
using System.Linq;

namespace KLIKRESIONGKIR
{
    /// <summary>
    /// Tool untuk verifikasi dan pembersihan data location yang salah matching
    /// </summary>
    public class DataVerificationTool
    {
        private readonly string _connectionString;

        public DataVerificationTool(string connectionString)
        {
            _connectionString = connectionString;
        }

        /// <summary>
        /// Menjalankan verifikasi lengkap data ongkir
        /// </summary>
        public async Task RunFullVerificationAsync()
        {
            Console.WriteLine("🔍 === VERIFIKASI DATA ONGKIR ===\n");
            await CheckSuspiciousLocationMatchingAsync()
            await VerifyLocationConsistencyAsync();
            await GenerateVerificationReportAsync();
        }

        /// <summary>
        /// Cek data yang kemungkinan salah matching (fuzzy match yang questionable)
        /// </summary>
        private async Task CheckSuspiciousLocationMatchingAsync()
        {
            Console.WriteLine("🚨 CEK PENCOCOKAN LOKASI YANG MENCURIGAKAN:");
            Console.WriteLine("=" + new string('=', 60));

            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            // Cari data dengan potensi pencocokan salah berdasarkan nama mirip tapi beda lokasi
            var suspiciousQuery = @"
                SELECT 
                    d.Id,
                    d.Asal_kabkota,
                    d.Asal_kecamatan, 
                    ak_asal.NamaKabKota as AsalKabKota,
                    akec_asal.NamaKecamatan as AsalKecamatan,
                    ak_asal.NamaProvinsi as AsalProvinsi,
                    COUNT(*) as RecordCount
                FROM data_ongkir d
                LEFT JOIN alamat_kabkota ak_asal ON d.Asal_kabkota = ak_asal.Id
                LEFT JOIN alamat_kecamatan akec_asal ON d.Asal_kecamatan = akec_asal.Id
                WHERE d.Asal_kecamatan IS NOT NULL
                GROUP BY d.Asal_kabkota, d.Asal_kecamatan
                ORDER BY RecordCount DESC
                LIMIT 10";

            using var cmd = new MySqlCommand(suspiciousQuery, connection);
            using var reader = await cmd.ExecuteReaderAsync();

            var suspiciousData = new List<object>();
            while (reader.Read())
            {
                suspiciousData.Add(new 
                {
                    AsalKabKota = reader["AsalKabKota"]?.ToString() ?? "Tidak Diketahui",
                    AsalKecamatan = reader["AsalKecamatan"]?.ToString() ?? "Tidak Diketahui",
                    AsalProvinsi = reader["AsalProvinsi"]?.ToString() ?? "Tidak Diketahui",
                    RecordCount = Convert.ToInt32(reader["RecordCount"] ?? 0)
                });
            }
            reader.Close();

            if (suspiciousData.Count > 0)
            {
                Console.WriteLine("📋 Asal Teratas berdasarkan Jumlah Record:");
                foreach (dynamic data in suspiciousData)
                {
                    Console.WriteLine($"  🗺️  {data.AsalKecamatan}, {data.AsalKabKota}, {data.AsalProvinsi} ({data.RecordCount} record)");
                }
                Console.WriteLine();
            }
        }

    /// <summary>
    /// Verifikasi konsistensi pencocokan lokasi
    /// </summary>
    private async Task VerifyLocationConsistencyAsync()
    {
        Console.WriteLine("🔍 VERIFIKASI PENCOCOKAN LOKASI:");
        Console.WriteLine("=" + new string('=', 60));

        // muat test case dari json.files route.json
        var routeConfig = await LoadRouteConfigAsync();
        if (routeConfig == null || routeConfig.Routes == null || !routeConfig.Routes.Any())
        {
            Console.WriteLine("❌ Gagal memuat rute dari routes.json atau tidak ada rute yang didefinisikan");
            return;
        }
        var testCases = new List<dynamic>();
        foreach (var route in routeConfig.Routes)
        {            
            if (!string.IsNullOrEmpty(route.Origin))
            {
                var parts = route.Origin.Split(',').Select(p => p.Trim()).ToArray();
                if (parts.Length >= 2)
                {                    
                    var searchTerm = parts[0];
                    var expectedKabkota = parts.Length > 1 ? parts[1] : "";
                    var expectedProvinsi = parts.Length > 2 ? parts[2] : "";
                    
                    testCases.Add(new { 
                        SearchTerm = searchTerm, 
                        ExpectedKabkota = expectedKabkota, 
                        ExpectedProvinsi = expectedProvinsi 
                    });
                }
            }
        }

        if (!testCases.Any())
        {
            Console.WriteLine("⚠️ Tidak ada test case yang valid yang dapat diekstrak dari routes.json");
            return;
        }

            var dbService = new DatabaseService(_connectionString);
            var verificationResults = new List<object>();

            foreach (var testCase in testCases)
            {
                var foundLocation = await dbService.FindLocationByNameAsync(testCase.SearchTerm);
                
                bool isCorrect = false;
                string actualLocation = "TIDAK DITEMUKAN";
                
                if (foundLocation != null)
                {
                    actualLocation = foundLocation.FullName;
                    // Normalisasi Format Kab. -> Kabupaten dan lainya
                    isCorrect = IsLocationMatch(actualLocation, testCase.ExpectedKabkota, testCase.ExpectedProvinsi);
                }

                verificationResults.Add(new
                {
                    SearchTerm = testCase.SearchTerm,
                    Expected = $"{testCase.ExpectedKabkota}, {testCase.ExpectedProvinsi}",
                    Actual = actualLocation,
                    IsCorrect = isCorrect
                });

                var status = isCorrect ? "✅" : "❌";
                var expectedNormalized = NormalizeLocationName(testCase.ExpectedKabkota);
                var expectedProvNormalized = NormalizeLocationName(testCase.ExpectedProvinsi);
                Console.WriteLine($"  {status} '{testCase.SearchTerm}' -> {actualLocation}");
                if (!isCorrect && foundLocation != null)
                {
                    Console.WriteLine($"    Expected: {expectedNormalized}, {expectedProvNormalized}");
                }
            }

            var correctCount = verificationResults.Count(r => ((dynamic)r).IsCorrect);
            var accuracy = (double)correctCount / verificationResults.Count * 100;
            
            Console.WriteLine($"\n📊 Akurasi Pencocokan Lokasi: {correctCount}/{verificationResults.Count} ({accuracy:F1}%)\n");
        }

        /// <summary>
        /// Generate laporan verifikasi komprehensif
        /// </summary>
        private async Task GenerateVerificationReportAsync()
        {
            Console.WriteLine("📊 LAPORAN VERIFIKASI DATABASE:");
            Console.WriteLine("=" + new string('=', 60));

            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            // 1. Total jumlah data
            var totalQuery = "SELECT COUNT(*) as Total FROM data_ongkir";
            using var totalCmd = new MySqlCommand(totalQuery, connection);
            var total = Convert.ToInt32(await totalCmd.ExecuteScalarAsync());

            // 2. Data berdasarkan provinsi asal
            var provinceQuery = @"
                SELECT 
                    ak.NamaProvinsi,
                    COUNT(*) as RecordCount
                FROM data_ongkir d
                LEFT JOIN alamat_kabkota ak ON d.Asal_kabkota = ak.Id 
                GROUP BY ak.NamaProvinsi
                ORDER BY RecordCount DESC";

            using var provCmd = new MySqlCommand(provinceQuery, connection);
            using var provReader = await provCmd.ExecuteReaderAsync();

            Console.WriteLine($"📁 Total Record: {total:N0}\n");
            Console.WriteLine("📍 Record berdasarkan Provinsi Asal:");
            
            while (provReader.Read())
            {
                var province = provReader["NamaProvinsi"]?.ToString() ?? "Tidak Diketahui";
                var count = Convert.ToInt32(provReader["RecordCount"] ?? 0);
                var percentage = (double)count / total * 100;
                
                Console.WriteLine($"  {province}: {count:N0} record ({percentage:F1}%)");
            }
            provReader.Close();

            // 3. Timestamp data terbaru
            var latestQuery = "SELECT MAX(Created_at) as Latest, MIN(Created_at) as Oldest FROM data_ongkir";
            using var latestCmd = new MySqlCommand(latestQuery, connection);
            using var latestReader = await latestCmd.ExecuteReaderAsync();
            
            if (latestReader.Read())
            {
                Console.WriteLine($"\n⏰ Rentang Data:");
                Console.WriteLine($"  Terlama: {latestReader["Oldest"]}");
                Console.WriteLine($"  Terbaru: {latestReader["Latest"]}");
            }

            Console.WriteLine("\n✅ Verifikasi selesai!");
        }

        /// <summary>
        /// Membersihkan data dengan pencocokan lokasi yang salah
        /// </summary>
        public async Task CleanWrongLocationDataAsync(bool dryRun = true)
        {
            Console.WriteLine($"{(dryRun ? "🔍 [UJI COBA]" : "🗑️")} MEMBERSIHKAN DATA LOKASI SALAH:");
            Console.WriteLine("=" + new string('=', 60));

            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            // Contoh: Data yang Asal_kecamatan tidak cocok dengan Asal_kabkota
            var wrongMatchQuery = @"
                SELECT 
                    d.Id,
                    d.Asal_kabkota,
                    d.Asal_kecamatan,
                    ak.NamaKabKota,
                    akec.NamaKecamatan,
                    akec.IdKabKota as CorrectKabKota
                FROM data_ongkir d
                LEFT JOIN alamat_kabkota ak ON d.Asal_kabkota = ak.Id
                LEFT JOIN alamat_kecamatan akec ON d.Asal_kecamatan = akec.Id
                WHERE d.Asal_kecamatan IS NOT NULL 
                AND d.Asal_kabkota != akec.IdKabKota
                LIMIT 100";

            using var cmd = new MySqlCommand(wrongMatchQuery, connection);
            using var reader = await cmd.ExecuteReaderAsync();

            var wrongData = new List<int>();
            while (reader.Read())
            {
                var id = Convert.ToInt32(reader["Id"] ?? 0);
                var kabkota = reader["NamaKabKota"]?.ToString() ?? "Tidak Diketahui";
                var kecamatan = reader["NamaKecamatan"]?.ToString() ?? "Tidak Diketahui";
                
                wrongData.Add(id);
                Console.WriteLine($"  ❌ ID {id}: Tidak cocok - {kecamatan} seharusnya tidak ada di {kabkota}");
            }
            reader.Close();

            if (wrongData.Count > 0)
            {
                Console.WriteLine($"\n🚨 Ditemukan {wrongData.Count} record dengan pencocokan lokasi yang salah!");
                
                if (!dryRun)
                {
                    foreach (var id in wrongData)
                    {
                        var deleteQuery = "DELETE FROM data_ongkir WHERE Id = @id";
                        using var deleteCmd = new MySqlCommand(deleteQuery, connection);
                        deleteCmd.Parameters.AddWithValue("@id", id);
                        await deleteCmd.ExecuteNonQueryAsync();
                        Console.WriteLine($"    🗑️ Deleted record ID: {id}");
                    }
                    Console.WriteLine($"\n✅ Berhasil membersihkan {wrongData.Count} record yang salah!");
                }
                else
                {
                    Console.WriteLine($"\n💡 Jalankan dengan dryRun=false untuk menghapus {wrongData.Count} record yang salah ini.");
                }
            }
            else
            {
                Console.WriteLine("✅ Tidak ditemukan pencocokan lokasi yang salah!");
            }
        }

    /// <summary>
    /// Uji algoritma pencocokan lokasi dengan berbagai input
    /// </summary>
    public async Task TestLocationMatchingAsync()
    {
        Console.WriteLine("🧪 PENGUJIAN ALGORITMA PENCOCOKAN LOKASI:");
        Console.WriteLine("=" + new string('=', 60));

        var dbService = new DatabaseService(_connectionString);
        
        // Muat test inputs dari routes.json
        var routeConfig = await LoadRouteConfigAsync();
        var testInputs = new List<string>();
        
        if (routeConfig != null && routeConfig.Routes != null && routeConfig.Routes.Any())
        {
            // Ekstrak nama lokasi unik untuk testing
            var allLocations = new HashSet<string>();
            
            foreach (var route in routeConfig.Routes)
            {
                if (!string.IsNullOrEmpty(route.Origin))
                {
                    var originParts = route.Origin.Split(',').Select(p => p.Trim()).ToArray();
                    if (originParts.Length > 0) allLocations.Add(originParts[0]);
                }
                
                if (!string.IsNullOrEmpty(route.Destination))
                {
                    var destParts = route.Destination.Split(',').Select(p => p.Trim()).ToArray();
                    if (destParts.Length > 0) allLocations.Add(destParts[0]);
                }
            }
            
            testInputs = allLocations.ToList();
            
            // negative test case
            testInputs.Add("NoLocationFound");
        }
        
        if (!testInputs.Any())
        {
            Console.WriteLine("⚠️ Tidak ada input test yang valid yang dapat diekstrak dari routes.json");
            return;
        }

            foreach (var input in testInputs)
            {
                Console.WriteLine($"\n🔍 Testing: '{input}'");
                var result = await dbService.FindLocationByNameAsync(input);
                
                if (result != null)
                {
                    Console.WriteLine($"  📍 Hasil: {result.FullName}");
                    Console.WriteLine($"  🗂️  Tipe: {(result.IdKecamatan.HasValue ? "Kecamatan" : "Kabupaten/Kota")}");
                    Console.WriteLine($"  🆔 ID: Kabkota={result.IdKabKota}, Kecamatan={result.IdKecamatan}");
                }
                else
                {
                    Console.WriteLine($"  ❌ Tidak ditemukan pencocokan");
                }
            }
        }

    /// <summary>
    /// Static method untuk menjalankan tool verifikasi secara interaktif
    /// </summary>
    public static async Task RunInteractiveAsync()
    {
        Console.WriteLine("🛠️ === TOOL VERIFIKASI DATA ===\n");

        // Muat connection string dari appsettings.json
        var appConfig = await LoadAppConfigAsync();
        if (appConfig == null || appConfig.Database == null)
        {
            Console.WriteLine("❌ Gagal memuat konfigurasi database dari appsettings.json");
            return;
        }
        
        var connectionString = appConfig.Database.GetConnectionString();
        Console.WriteLine($"📊 Menggunakan database: {appConfig.Database.Server}:{appConfig.Database.Port}/{appConfig.Database.Database}");

        var verificationTool = new DataVerificationTool(connectionString);

            try
            {
                // Uji koneksi
                var dbService = new DatabaseService(connectionString);
                if (!await dbService.TestConnectionAsync())
                {
                    Console.WriteLine("❌ Koneksi database gagal!");
                    return;
                }

                Console.WriteLine("✅ Database terhubung dengan sukses!\n");

                // Menu
                while (true)
                {
                    Console.WriteLine("\n📋 MENU VERIFIKASI:");
                    Console.WriteLine("1. Laporan Verifikasi Lengkap");
                    Console.WriteLine("2. Uji Pencocokan Lokasi");
                    Console.WriteLine("3. Bersihkan Data Lokasi Salah (Uji Coba)");
                    Console.WriteLine("4. Bersihkan Data Lokasi Salah (Eksekusi)");
                    Console.WriteLine("5. Keluar");
                    
                    Console.Write("\nPilih opsi (1-5): ");
                    var choice = Console.ReadLine()?.Trim();

                    switch (choice)
                    {
                        case "1":
                            await verificationTool.RunFullVerificationAsync();
                            break;
                            
                        case "2":
                            await verificationTool.TestLocationMatchingAsync();
                            break;
                            
                        case "3":
                            await verificationTool.CleanWrongLocationDataAsync(dryRun: true);
                            break;
                            
                        case "4":
                            Console.WriteLine("\n⚠️  PERINGATAN: Ini akan menghapus data yang salah secara permanen!");
                            Console.Write("Ketik 'KONFIRMASI' untuk melanjutkan: ");
                            if (Console.ReadLine()?.Trim().ToUpper() == "KONFIRMASI")
                            {
                                await verificationTool.CleanWrongLocationDataAsync(dryRun: false);
                            }
                            else
                            {
                                Console.WriteLine("❌ Operasi dibatalkan.");
                            }
                            break;
                            
                        case "5":
                            Console.WriteLine("👋 Sampai jumpa!");
                            return;
                            
                        default:
                            Console.WriteLine("❌ Pilihan tidak valid. Silakan pilih 1-5.");
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Error: {ex.Message}");
                Console.WriteLine("\nTekan tombol apa saja untuk keluar...");
                Console.ReadKey();
            }
        }
    
    /// <summary>
    /// Normalisasi nama lokasi seperti yang dilakukan di scraper
    /// </summary>
    private static string NormalizeLocationName(string locationName)
    {
        if (string.IsNullOrEmpty(locationName)) return string.Empty;
        
        return locationName
            .Replace("Kab. ", "")
            .Replace("Kabupaten ", "")
            .Replace("Kota ", "")
            .Replace("Daerah Istimewa ", "")
            .Replace("DI ", "")
            .Replace("DKI ", "")
            .Replace("Sumatera", "Sumatra")  // Handle variasi ejaan
            .Replace("Sumatra", "Sumatra")   // Normalisasi ke Sumatra
            .Trim();
    }
    
    /// <summary>
    /// Cek apakah lokasi cocok dengan menggunakan normalisasi
    /// </summary>
    private static bool IsLocationMatch(string actualFullName, string expectedKabkota, string expectedProvinsi)
    {
        if (string.IsNullOrEmpty(actualFullName)) return false;
        
        // Normalisasi semua string
        var actualNormalized = NormalizeLocationName(actualFullName).ToLower();
        var expectedKabNormalized = NormalizeLocationName(expectedKabkota).ToLower();
        var expectedProvNormalized = NormalizeLocationName(expectedProvinsi).ToLower();
        
        // Handle kasus khusus untuk provinsi
        if (expectedProvNormalized.Contains("sumatera") || expectedProvNormalized.Contains("sumatra"))
        {
            expectedProvNormalized = expectedProvNormalized.Replace("sumatera", "sumatra");
        }
        
        // Cek apakah kedua komponen ada dalam string aktual
        bool kabkotaMatch = string.IsNullOrEmpty(expectedKabNormalized) || 
                           actualNormalized.Contains(expectedKabNormalized);
        bool provinsiMatch = string.IsNullOrEmpty(expectedProvNormalized) || 
                            actualNormalized.Contains(expectedProvNormalized) ||
                            // Handle variasi ejaan provinsi
                            (expectedProvNormalized.Contains("sumatra") && actualNormalized.Contains("sumatra")) ||
                            (expectedProvNormalized.Contains("sumatera") && actualNormalized.Contains("sumatra"));
        
        return kabkotaMatch && provinsiMatch;
    }
    
    /// <summary>
    /// Muat konfigurasi aplikasi dari appsettings.json
    /// </summary>
    private static async Task<Models.AppConfig> LoadAppConfigAsync()
    {
        try
        {
            var configPath = "appsettings.json";
            if (!File.Exists(configPath))
            {
                Console.WriteLine($"File konfigurasi tidak ditemukan: {configPath}");
                return null;
            }

            var json = await File.ReadAllTextAsync(configPath);
            var config = Newtonsoft.Json.JsonConvert.DeserializeObject<Models.AppConfig>(json);

            if (config.Database == null)
            {
                Console.WriteLine("Konfigurasi database tidak ada di appsettings.json");
                return null;
            }

            return config;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error memuat konfigurasi aplikasi: {ex.Message}");
            return null;
        }
    }
    
    /// <summary>
    /// Muat konfigurasi rute dari routes.json
    /// </summary>
    private static async Task<Models.RouteConfig> LoadRouteConfigAsync()
    {
        try
        {
            var routePath = "routes.json";
            if (!File.Exists(routePath))
            {
                Console.WriteLine($"File konfigurasi rute tidak ditemukan: {routePath}");
                return null;
            }

            var json = await File.ReadAllTextAsync(routePath);
            var config = Newtonsoft.Json.JsonConvert.DeserializeObject<Models.RouteConfig>(json);
            return config;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error memuat konfigurasi rute: {ex.Message}");
            return null;
        }
    }
}
}
