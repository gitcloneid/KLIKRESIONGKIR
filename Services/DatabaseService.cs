using MySql.Data.MySqlClient;
using KLIKRESIONGKIR.Models;

namespace KLIKRESIONGKIR.Services
{
    public class DatabaseService
    {
        private readonly string _connectionString;

        public DatabaseService(string connectionString)
        {
            _connectionString = connectionString;
        }

        public async Task<bool> TestConnectionAsync()
        {
            try
            {
                using var connection = new MySqlConnection(_connectionString);
                await connection.OpenAsync();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error connecting to database: {ex.Message}");
                return false;
            }
        }

        public async Task<int> InsertOrGetJasaPengirimanAsync(string courierCode, string courierName)
        {
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            // kek kurir
            const string selectQuery = "SELECT Id FROM jasa_pengiriman WHERE Nama = @nama";
            using var selectCmd = new MySqlCommand(selectQuery, connection);
            selectCmd.Parameters.AddWithValue("@nama", courierName);
            
            var existingId = await selectCmd.ExecuteScalarAsync();
            if (existingId != null)
            {
                return Convert.ToInt32(existingId);
            }

            // new kurir
            const string insertQuery = "INSERT INTO jasa_pengiriman (Nama) VALUES (@nama); SELECT LAST_INSERT_ID();";
            using var insertCmd = new MySqlCommand(insertQuery, connection);
            insertCmd.Parameters.AddWithValue("@nama", courierName);
            
            var newId = await insertCmd.ExecuteScalarAsync();
            return Convert.ToInt32(newId);
        }

        public async Task<int> InsertOrGetJenisLayananAsync(string serviceName, int jasaPengirimanId)
        {
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            // cek service
            const string selectQuery = @"SELECT Id FROM jenis_layanan 
                                       WHERE Nama = @nama AND Id_jasa_pengiriman = @jasaId";
            using var selectCmd = new MySqlCommand(selectQuery, connection);
            selectCmd.Parameters.AddWithValue("@nama", serviceName);
            selectCmd.Parameters.AddWithValue("@jasaId", jasaPengirimanId);
            
            var existingId = await selectCmd.ExecuteScalarAsync();
            if (existingId != null)
            {
                return Convert.ToInt32(existingId);
            }

            // Insert new service
            const string insertQuery = @"INSERT INTO jenis_layanan (Nama, Id_jasa_pengiriman) 
                                       VALUES (@nama, @jasaId); SELECT LAST_INSERT_ID();";
            using var insertCmd = new MySqlCommand(insertQuery, connection);
            insertCmd.Parameters.AddWithValue("@nama", serviceName);
            insertCmd.Parameters.AddWithValue("@jasaId", jasaPengirimanId);
            
            var newId = await insertCmd.ExecuteScalarAsync();
            return Convert.ToInt32(newId);
        }



        /// <summary>
        /// menyesuaikan matching dengan database
        /// </summary>
        /// <returns></returns>
        public async Task<DatabaseLocation> FindLocationByNameAsync(string locationName)
        {
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            Console.WriteLine($"🔍 Searching for location: '{locationName}'");

            // Clean location 
            var cleanName = CleanLocationName(locationName);
            var originalInput = locationName.Trim();
            Console.WriteLine($"  🧹 Cleaned name: '{cleanName}'");

            // Determine search preference based on original input
            bool preferKabupaten = originalInput.StartsWith("Kabupaten", StringComparison.OrdinalIgnoreCase) ||
                                 originalInput.StartsWith("Kab.", StringComparison.OrdinalIgnoreCase);
            bool preferKota = originalInput.StartsWith("Kota", StringComparison.OrdinalIgnoreCase);

            Console.WriteLine($"  🎯 Search preference: {(preferKabupaten ? "Kabupaten" : preferKota ? "Kota" : "Auto")}");

            // Step 1: Try EXACT match in kabkota with proper prioritization and space normalization
            var normalizedCleanName = NormalizeLocationName(cleanName);
            Console.WriteLine($"  🔄 Normalized name: '{normalizedCleanName}'");

            var exactKabQuery = @"SELECT Id, NamaKabKota as Name, 
                                CONCAT(NamaKabKota, ', ', NamaProvinsi) as FullName,
                                Id as IdKabKota, 1 as MatchType,
                                CASE 
                                    WHEN NamaKabKota LIKE 'Kab. %' OR NamaKabKota LIKE 'Kabupaten %' THEN 1
                                    WHEN NamaKabKota LIKE 'Kota %' THEN 2
                                    ELSE 3
                                END as TypePriority
                                FROM alamat_kabkota 
                                WHERE (LOWER(REPLACE(REPLACE(REPLACE(NamaKabKota, 'Kab. ', ''), 'Kabupaten ', ''), 'Kota ', '')) = LOWER(@cleanName)
                                OR LOWER(NamaKabKota) = LOWER(@locationName)
                                OR LOWER(REPLACE(REPLACE(REPLACE(REPLACE(NamaKabKota, 'Kab. ', ''), 'Kabupaten ', ''), 'Kota ', ''), ' ', '')) = LOWER(@normalizedName))
                                ORDER BY 
                                    CASE 
                                        WHEN @preferKabupaten = 1 THEN TypePriority
                                        WHEN @preferKota = 1 AND TypePriority = 2 THEN 1
                                        WHEN @preferKota = 1 AND TypePriority = 1 THEN 2
                                        ELSE TypePriority
                                    END,
                                    NamaKabKota
                                LIMIT 1";

            using var exactKabCmd = new MySqlCommand(exactKabQuery, connection);
            exactKabCmd.Parameters.AddWithValue("@cleanName", cleanName);
            exactKabCmd.Parameters.AddWithValue("@locationName", locationName);
            exactKabCmd.Parameters.AddWithValue("@normalizedName", normalizedCleanName);
            exactKabCmd.Parameters.AddWithValue("@preferKabupaten", preferKabupaten ? 1 : 0);
            exactKabCmd.Parameters.AddWithValue("@preferKota", preferKota ? 1 : 0);

            using var exactKabReader = await exactKabCmd.ExecuteReaderAsync();
            if (exactKabReader.Read())
            {
                var result = new DatabaseLocation
                {
                    Id = exactKabReader.GetInt32(0),
                    Name = exactKabReader.GetString(1),
                    FullName = exactKabReader.GetString(2),
                    IdKabKota = exactKabReader.GetInt32(3),
                    IdKecamatan = null,
                    IdDesa = null
                };

                // Validate if the match is appropriate
                var matchType = GetLocationMatchType(result.Name);
                Console.WriteLine($"✅ Location found: {result.FullName} (Exact {matchType} match)");

                // Log potential mismatch warning
                if (preferKabupaten && matchType == "Kota")
                {
                    Console.WriteLine($"  ⚠️ WARNING: Input suggests Kabupaten but matched to Kota");
                }
                else if (preferKota && matchType == "Kabupaten")
                {
                    Console.WriteLine($"  ⚠️ WARNING: Input suggests Kota but matched to Kabupaten");
                }

                return result;
            }
            exactKabReader.Close();

            // Step 2: Try EXACT match in kecamatan (prioritize exact name match)
            var exactKecQuery = @"SELECT Id, NamaKecamatan as Name, 
                                CONCAT(NamaKecamatan, ', ', (SELECT NamaKabKota FROM alamat_kabkota WHERE Id = alamat_kecamatan.IdKabKota), ', ', (SELECT NamaProvinsi FROM alamat_kabkota WHERE Id = alamat_kecamatan.IdKabKota)) as FullName,
                                IdKabKota, Id as IdKecamatan, 2 as MatchType
                                FROM alamat_kecamatan 
                                WHERE LOWER(NamaKecamatan) = LOWER(@cleanName)
                                ORDER BY NamaKecamatan
                                LIMIT 1";

            using var exactKecCmd = new MySqlCommand(exactKecQuery, connection);
            exactKecCmd.Parameters.AddWithValue("@cleanName", cleanName);

            using var exactKecReader = await exactKecCmd.ExecuteReaderAsync();
            if (exactKecReader.Read())
            {
                var result = new DatabaseLocation
                {
                    Id = exactKecReader.GetInt32(0),
                    Name = exactKecReader.GetString(1),
                    FullName = exactKecReader.GetString(2),
                    IdKabKota = exactKecReader.GetInt32(3),
                    IdKecamatan = exactKecReader.GetInt32(4),
                    IdDesa = null
                };
                Console.WriteLine($"✅ Location found: {result.FullName} (Exact Kecamatan match)");
                return result;
            }
            exactKecReader.Close();

            // Step 3: Try fuzzy match only if no exact match found
            var fuzzyQuery = @"SELECT Id, NamaKecamatan as Name, 
                              CONCAT(NamaKecamatan, ', ', (SELECT NamaKabKota FROM alamat_kabkota WHERE Id = alamat_kecamatan.IdKabKota), ', ', (SELECT NamaProvinsi FROM alamat_kabkota WHERE Id = alamat_kecamatan.IdKabKota)) as FullName,
                              IdKabKota, Id as IdKecamatan, 3 as MatchType
                              FROM alamat_kecamatan 
                              WHERE LOWER(NamaKecamatan) LIKE LOWER(@fuzzyPattern)
                              AND LOWER(NamaKecamatan) != LOWER(@cleanName)
                              ORDER BY LENGTH(NamaKecamatan), NamaKecamatan
                              LIMIT 1";

            using var fuzzyCmd = new MySqlCommand(fuzzyQuery, connection);
            fuzzyCmd.Parameters.AddWithValue("@fuzzyPattern", $"%{cleanName}%");
            fuzzyCmd.Parameters.AddWithValue("@cleanName", cleanName);

            using var fuzzyReader = await fuzzyCmd.ExecuteReaderAsync();
            if (fuzzyReader.Read())
            {
                var result = new DatabaseLocation
                {
                    Id = fuzzyReader.GetInt32(0),
                    Name = fuzzyReader.GetString(1),
                    FullName = fuzzyReader.GetString(2),
                    IdKabKota = fuzzyReader.GetInt32(3),
                    IdKecamatan = fuzzyReader.GetInt32(4),
                    IdDesa = null
                };
                Console.WriteLine($"⚠️  Location found: {result.FullName} (Fuzzy Kecamatan match - please verify!)");
                return result;
            }

            Console.WriteLine($"❌ No matching location found for: '{locationName}'");
            return null;
        }


        private string CleanLocationName(string locationName)
        {
            return locationName
                .Replace("Kab. ", "")
                .Replace("Kabupaten ", "")
                .Replace("Kota ", "")
                .Replace("Daerah Istimewa ", "")
                .Replace("DI ", "")
                .Replace("DKI ", "")
                .Trim();
        }
        
        /// <summary>
        /// Generate normalized version of location name for comparison
        /// Handles space variations like "Gunungkidul" vs "Gunung Kidul"
        /// </summary>
        private string NormalizeLocationName(string locationName)
        {
            if (string.IsNullOrEmpty(locationName)) return string.Empty;
            
            return locationName
                .ToLower()
                .Replace(" ", "")
                .Replace("-", "")
                .Replace("_", "")
                .Trim();
        }
        
        /// <summary>
        /// Determine the type of location (Kabupaten/Kota) from database name
        /// </summary>
        private string GetLocationMatchType(string databaseLocationName)
        {
            if (string.IsNullOrEmpty(databaseLocationName)) return "Unknown";
            
            if (databaseLocationName.StartsWith("Kab.") || databaseLocationName.StartsWith("Kabupaten"))
                return "Kabupaten";
            else if (databaseLocationName.StartsWith("Kota"))
                return "Kota";
            else
                return "Other";
        }

        private List<string> GenerateLocationVariations(string locationName)
        {
            var variations = new List<string>();
            var clean = CleanLocationName(locationName);
            
            // Add original and cleaned versions
            variations.Add(locationName);
            variations.Add(clean);
            
            // Add with common prefixes
            variations.Add($"Kota {clean}");
            variations.Add($"Kabupaten {clean}");
            variations.Add($"Kab. {clean}");
            
            // Handle special cases
            if (clean.ToLower().Contains("jakarta"))
            {
                variations.Add(clean.Replace("Jakarta", "DKI Jakarta"));
                variations.Add($"Kota Administarsi Jakarta {clean.Replace("Jakarta ", "")}");
            }
            
            if (clean.ToLower().Contains("yogyakarta") || clean.ToLower().Contains("yogya"))
            {
                variations.Add("Yogyakarta");
                variations.Add("Kota Yogyakarta");
                variations.Add("DI Yogyakarta");
            }
            
            return variations.Distinct().ToList();
        }

        private DatabaseLocation CreateDatabaseLocationFromReader(MySqlDataReader reader)
        {
            return new DatabaseLocation
            {
                Id = reader.GetInt32(0), // Id
                Name = reader.GetString(1), // Name
                FullName = reader.GetString(2), // FullName
                IdKabKota = reader.GetInt32(3), // IdKabKota
                IdKecamatan = null,
                IdDesa = null
            };
        }

        private DatabaseLocation CreateDatabaseLocationFromKecamatanReader(MySqlDataReader reader)
        {
            return new DatabaseLocation
            {
                Id = reader.GetInt32(0), // Id
                Name = reader.GetString(1), // Name
                FullName = reader.GetString(2), // FullName
                IdKabKota = reader.GetInt32(3), // IdKabKota
                IdKecamatan = reader.GetInt32(4), // IdKecamatan
                IdDesa = null
            };
        }

        public async Task<DataOperationResult> InsertDataOngkirAsync(
            DatabaseLocation origin, 
            DatabaseLocation destination, 
            int weight, 
            int layananId, 
            int price, 
            string duration,
            bool updateIfExists = false,
            string originalOriginInput = null,
            string originalDestinationInput = null)
        {
            try
            {
                using var connection = new MySqlConnection(_connectionString);
                await connection.OpenAsync();

               
                const string cQuery = @"SELECT Id, Harga, Durasi, Created_at FROM data_ongkir 
                                          WHERE Asal_kabkota = @asalKab 
                                          AND Asal_kecamatan <=> @asalKec
                                          AND Tujuan_kabkota = @tujuanKab 
                                          AND Tujuan_kecamatan <=> @tujuanKec
                                          AND Berat = @berat 
                                          AND Id_layanan = @layanan
                                          ORDER BY Created_at DESC LIMIT 1";

                using var checkCmd = new MySqlCommand(cQuery, connection);
                checkCmd.Parameters.AddWithValue("@asalKab", (object?)origin.IdKabKota ?? DBNull.Value);
                checkCmd.Parameters.AddWithValue("@asalKec", (object?)origin.IdKecamatan ?? DBNull.Value);
                checkCmd.Parameters.AddWithValue("@tujuanKab", (object?)destination.IdKabKota ?? DBNull.Value);
                checkCmd.Parameters.AddWithValue("@tujuanKec", (object?)destination.IdKecamatan ?? DBNull.Value);
                checkCmd.Parameters.AddWithValue("@berat", weight);
                checkCmd.Parameters.AddWithValue("@layanan", layananId);

                using var reader = await checkCmd.ExecuteReaderAsync();
                if (reader.Read())
                {
                    var existingId = reader.GetInt32(0); 
                    var existingPrice = Convert.ToInt32(reader.GetString(1)); 
                    var existingDuration = reader.GetString(2); 
                    var existingDate = reader.GetDateTime(3); 
                    reader.Close();

                    // Get current record detail for comparison
                    const string detailQuery = @"SELECT Asal_kecamatan, Tujuan_kecamatan FROM data_ongkir WHERE Id = @id";
                    using var detailCmd = new MySqlCommand(detailQuery, connection);
                    detailCmd.Parameters.AddWithValue("@id", existingId);
                    using var detailReader = await detailCmd.ExecuteReaderAsync();
                    
                    int? existingAsalKec = null;
                    int? existingTujuanKec = null;
                    
                    if (detailReader.Read())
                    {
                        existingAsalKec = detailReader.IsDBNull(0) ? null : detailReader.GetInt32(0);
                        existingTujuanKec = detailReader.IsDBNull(1) ? null : detailReader.GetInt32(1);
                    }
                    detailReader.Close();

                    // Check for enrichment opportunities (null -> filled kecamatan)
                    bool canEnrichOrigin = existingAsalKec == null && origin.IdKecamatan.HasValue;
                    bool canEnrichDestination = existingTujuanKec == null && destination.IdKecamatan.HasValue;
                    bool hasEnrichment = canEnrichOrigin || canEnrichDestination;
                    
                    // Check for price/duration changes
                    bool hasPriceChange = existingPrice != price || existingDuration != duration;
                    
                    // Determine update strategy
                    if (hasEnrichment || (hasPriceChange && updateIfExists))
                    {
                        var updateFields = new List<string>();
                        var enrichmentDetails = new List<string>();
                        
                        var updateQuery = "UPDATE data_ongkir SET ";
                        var updateParams = new List<(string, object)>();
                        
                        // Always update price and duration if provided
                        if (hasPriceChange)
                        {
                            updateFields.Add("Harga = @harga");
                            updateFields.Add("Durasi = @durasi");
                            updateParams.Add(("@harga", price.ToString()));
                            updateParams.Add(("@durasi", duration ?? ""));
                        }
                        
                        // Update kecamatan if enrichment is possible
                        if (canEnrichOrigin)
                        {
                            updateFields.Add("Asal_kecamatan = @asalKec");
                            updateParams.Add(("@asalKec", origin.IdKecamatan!.Value));
                            enrichmentDetails.Add($"Origin enriched: {origin.FullName}");
                        }
                        
                        if (canEnrichDestination)
                        {
                            updateFields.Add("Tujuan_kecamatan = @tujuanKec");
                            updateParams.Add(("@tujuanKec", destination.IdKecamatan!.Value));
                            enrichmentDetails.Add($"Destination enriched: {destination.FullName}");
                        }
                        
                        updateFields.Add("Updated_at = @updated");
                        updateParams.Add(("@updated", DateTime.Now));
                        updateParams.Add(("@id", existingId));
                        
                        updateQuery += string.Join(", ", updateFields) + " WHERE Id = @id";
                        
                        using var updateCmd = new MySqlCommand(updateQuery, connection);
                        foreach (var (paramName, paramValue) in updateParams)
                        {
                            updateCmd.Parameters.AddWithValue(paramName, paramValue);
                        }
                        
                        await updateCmd.ExecuteNonQueryAsync();
                        
                        var changeDetail = "";
                        if (hasPriceChange)
                            changeDetail += $"Price: Rp{existingPrice:N0} -> Rp{price:N0}, Duration: {existingDuration} -> {duration}";
                        if (enrichmentDetails.Any())
                            changeDetail += (changeDetail.Length > 0 ? "; " : "") + string.Join("; ", enrichmentDetails);
                        
                        return new DataOperationResult 
                        { 
                            Success = true, 
                            WasDuplicate = true, 
                            WasUpdated = hasPriceChange,
                            WasEnriched = hasEnrichment,
                            DetailMessage = changeDetail,
                            EnrichmentDetails = hasEnrichment ? string.Join("; ", enrichmentDetails) : null
                        };
                    }
                    else if (hasPriceChange && !updateIfExists)
                    {
                        var changeDetail = $"Price: Rp{existingPrice:N0} -> Rp{price:N0}, Duration: {existingDuration} -> {duration}";
                        return new DataOperationResult 
                        { 
                            Success = true, 
                            WasDuplicate = true, 
                            WasUpdated = false,
                            DetailMessage = $"Skipped update: {changeDetail}"
                        };
                    }
                    else
                    {
                        return new DataOperationResult 
                        { 
                            Success = true, 
                            WasDuplicate = true, 
                            WasUpdated = false,
                            DetailMessage = $"Exact duplicate (Last updated: {existingDate:yyyy-MM-dd HH:mm})"
                        };
                    }
                }
                reader.Close();

                // data baru
                const string iQuery = @"INSERT INTO data_ongkir 
                                           (Asal_kabkota, Asal_kecamatan, Asal_desa, 
                                            Tujuan_kabkota, Tujuan_kecamatan, Tujuan_desa, 
                                            Berat, Id_layanan, Durasi, Harga, Created_at) 
                                           VALUES 
                                           (@asalKab, @asalKec, @asalDesa, 
                                            @tujuanKab, @tujuanKec, @tujuanDesa, 
                                            @berat, @layanan, @durasi, @harga, @created)";

                using var insertCmd = new MySqlCommand(iQuery, connection);
                insertCmd.Parameters.AddWithValue("@asalKab", (object?)origin.IdKabKota ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@asalKec", (object?)origin.IdKecamatan ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@asalDesa", (object?)origin.IdDesa ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@tujuanKab", (object?)destination.IdKabKota ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@tujuanKec", (object?)destination.IdKecamatan ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@tujuanDesa", (object?)destination.IdDesa ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@berat", weight);
                insertCmd.Parameters.AddWithValue("@layanan", layananId);
                insertCmd.Parameters.AddWithValue("@durasi", duration ?? "");
                insertCmd.Parameters.AddWithValue("@harga", price.ToString());
                insertCmd.Parameters.AddWithValue("@created", DateTime.Now);

                await insertCmd.ExecuteNonQueryAsync();
                
                return new DataOperationResult 
                { 
                    Success = true, 
                    WasDuplicate = false, 
                    WasUpdated = false,
                    DetailMessage = "New data inserted successfully"
                };
            }
            catch (Exception ex)
            {
                return new DataOperationResult 
                { 
                    Success = false, 
                    WasDuplicate = false, 
                    WasUpdated = false,
                    ErrorMessage = ex.Message,
                    DetailMessage = $"Database error during insert: {ex.Message}"
                };
            }
        }

        public async Task<List<DatabaseLocation>> SearchLocationsAsync(string searchTerm, int limit = 10)
        {
            var locations = new List<DatabaseLocation>();
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            var cleanTerm = searchTerm.Replace("Kab. ", "").Replace("Kabupaten ", "").Replace("Kota ", "").Trim();
            var searchPattern = $"%{cleanTerm}%";

            // kec
            var query = @"SELECT Id, NamaKecamatan as Name, 
                         CONCAT(NamaKecamatan, ', ', NamaKabKota, ', ', NamaProvinsi) as FullName,
                         IdKabKota, Id as IdKecamatan, NULL as IdDesa
                         FROM alamat_kecamatan 
                         WHERE NamaKecamatan LIKE @pattern OR NamaAlt LIKE @pattern
                         UNION ALL
                         SELECT Id, NamaKabKota as Name, 
                         CONCAT(NamaKabKota, ', ', NamaProvinsi) as FullName,
                         Id as IdKabKota, NULL as IdKecamatan, NULL as IdDesa
                         FROM alamat_kabkota 
                         WHERE NamaKabKota LIKE @pattern OR NamaAlt LIKE @pattern
                         LIMIT @limit";

            using var cmd = new MySqlCommand(query, connection);
            cmd.Parameters.AddWithValue("@pattern", searchPattern);
            cmd.Parameters.AddWithValue("@limit", limit);

            using var reader = await cmd.ExecuteReaderAsync();
            while (reader.Read())
            {
                locations.Add(new DatabaseLocation
                {
                    Id = reader.GetInt32(0), 
                    Name = reader.GetString(1), 
                    FullName = reader.GetString(2), 
                    IdKabKota = reader.IsDBNull(3) ? null : reader.GetInt32(3), 
                    IdKecamatan = reader.IsDBNull(4) ? null : reader.GetInt32(4), 
                    IdDesa = null
                });
            }

            return locations;
        }

        /// <summary>
        /// Menghitung statistik data ongkir untuk analisis duplikasi
        /// </summary>
        public async Task<object> GetDataOngkirStatsAsync()
        {
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            var statsQuery = @"SELECT 
                             COUNT(*) as TotalRecords,
                             COUNT(DISTINCT CONCAT(Asal_kabkota, '-', Tujuan_kabkota, '-', Berat, '-', Id_layanan)) as UniqueRoutes,
                             COUNT(DISTINCT Id_layanan) as UniqueServices,
                             COUNT(DISTINCT Berat) as UniqueWeights,
                             MAX(Created_at) as LatestRecord,
                             MIN(Created_at) as OldestRecord
                             FROM data_ongkir";

            using var cmd = new MySqlCommand(statsQuery, connection);
            using var reader = await cmd.ExecuteReaderAsync();
            
            if (reader.Read())
            {
                return new
                {
                    TotalRecords = reader.GetInt32(0), // COUNT(*)
                    UniqueRoutes = reader.GetInt32(1), // DISTINCT routes
                    UniqueServices = reader.GetInt32(2), // DISTINCT services
                    UniqueWeights = reader.GetInt32(3), // DISTINCT weights
                    LatestRecord = reader.IsDBNull(4) ? (DateTime?)null : reader.GetDateTime(4),
                    OldestRecord = reader.IsDBNull(5) ? (DateTime?)null : reader.GetDateTime(5)
                };
            }

            return null;
        }

        /// <summary>
        /// Mencari data duplikat berdasarkan kombinasi route-weight-service
        /// </summary>
        public async Task<List<object>> FindDuplicateDataAsync(int limit = 50)
        {
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            var duplicateQuery = @"SELECT 
                                 Asal_kabkota, Asal_kecamatan, Tujuan_kabkota, Tujuan_kecamatan, 
                                 Berat, Id_layanan, COUNT(*) as DuplicateCount,
                                 GROUP_CONCAT(Id ORDER BY Created_at DESC) as RecordIds,
                                 GROUP_CONCAT(Harga ORDER BY Created_at DESC) as Prices,
                                 GROUP_CONCAT(Created_at ORDER BY Created_at DESC) as Timestamps
                                 FROM data_ongkir 
                                 GROUP BY Asal_kabkota, Asal_kecamatan, Tujuan_kabkota, Tujuan_kecamatan, Berat, Id_layanan
                                 HAVING COUNT(*) > 1
                                 ORDER BY DuplicateCount DESC
                                 LIMIT @limit";

            using var cmd = new MySqlCommand(duplicateQuery, connection);
            cmd.Parameters.AddWithValue("@limit", limit);

            var duplicates = new List<object>();
            using var reader = await cmd.ExecuteReaderAsync();
            
            while (reader.Read())
            {
                duplicates.Add(new
                {
                    AsalKabkota = reader.IsDBNull(0) ? (int?)null : reader.GetInt32(0),  // kabkota
                    AsalKecamatan = reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1), // kec
                    TujuanKabkota = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2), // kabkota
                    TujuanKecamatan = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3), // tujuannkec
                    Berat = reader.GetInt32(4), 
                    IdLayanan = reader.GetInt32(5), 
                    DuplicateCount = reader.GetInt32(6), // COUNT(*)
                    RecordIds = reader.GetString(7), // GROUP_CONCAT(Id...)
                    Prices = reader.GetString(8), // GROUP_CONCAT(Harga...)
                    Timestamps = reader.GetString(9) // GROUP_CONCAT(Created_at...)
                });
            }

            return duplicates;
        }

        /// <summary>
        /// Menghapus data duplikat, menyimpan yang paling baru
        /// </summary>
        public async Task<int> CleanDuplicateDataAsync(bool dryRun = true)
        {
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            var duplicates = await FindDuplicateDataAsync(1000);
            var deletedCount = 0;

            foreach (dynamic duplicate in duplicates)
            {
                var recordIds = ((string)duplicate.RecordIds).Split(',');
                for (int i = 1; i < recordIds.Length; i++)
                {
                    if (int.TryParse(recordIds[i], out int recordId))
                    {
                        if (!dryRun)
                        {
                            const string deleteQuery = "DELETE FROM data_ongkir WHERE Id = @id";
                            using var deleteCmd = new MySqlCommand(deleteQuery, connection);
                            deleteCmd.Parameters.AddWithValue("@id", recordId);
                            await deleteCmd.ExecuteNonQueryAsync();
                        }
                        
                        deletedCount++;
                        Console.WriteLine($"{(dryRun ? "[DRY RUN] Would delete" : "Deleted")} record ID: {recordId}");
                    }
                }
            }

            if (dryRun)
            {
                Console.WriteLine($"\n📊 DRY RUN SUMMARY: Found {deletedCount} duplicate records that would be deleted.");
                Console.WriteLine("💡 Run with dryRun=false to actually delete the duplicates.");
            }
            else
            {
                Console.WriteLine($"\n✅ CLEANUP COMPLETE: Deleted {deletedCount} duplicate records.");
            }

            return deletedCount;
        }
        
        /// <summary>
        /// Mendeteksi dan membersihkan data dengan wrong location matching (Kota vs Kabupaten)
        /// </summary>
        public async Task<int> AnalyzeAndFixWrongLocationMatchingAsync(bool dryRun = true)
        {
            using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();

            Console.WriteLine($"{(dryRun ? "🔍 [ANALYSIS]" : "🔧 [FIXING]")} WRONG LOCATION MATCHING:");
            Console.WriteLine("=" + new string('=', 60));
            
            // Query untuk mencari potensi wrong matching:
            // 1. Data yang kecamatan tidak sesuai dengan kabkota parent-nya
            var wrongMatchQuery = @"
                SELECT DISTINCT
                    d.Id,
                    d.Asal_kabkota,
                    d.Asal_kecamatan,
                    ak_asal.NamaKabKota as AsalKabKotaName,
                    akec_asal.NamaKecamatan as AsalKecamatanName,
                    akec_asal.IdKabKota as CorrectAsalKabKota,
                    d.Tujuan_kabkota,
                    d.Tujuan_kecamatan,
                    ak_tujuan.NamaKabKota as TujuanKabKotaName,
                    akec_tujuan.NamaKecamatan as TujuanKecamatanName,
                    akec_tujuan.IdKabKota as CorrectTujuanKabKota,
                    jl.Nama as LayananName,
                    jp.Nama as JasaName
                FROM data_ongkir d
                LEFT JOIN alamat_kabkota ak_asal ON d.Asal_kabkota = ak_asal.Id
                LEFT JOIN alamat_kecamatan akec_asal ON d.Asal_kecamatan = akec_asal.Id
                LEFT JOIN alamat_kabkota ak_tujuan ON d.Tujuan_kabkota = ak_tujuan.Id  
                LEFT JOIN alamat_kecamatan akec_tujuan ON d.Tujuan_kecamatan = akec_tujuan.Id
                LEFT JOIN jenis_layanan jl ON d.Id_layanan = jl.Id
                LEFT JOIN jasa_pengiriman jp ON jl.Id_jasa_pengiriman = jp.Id
                WHERE 
                    (d.Asal_kecamatan IS NOT NULL AND d.Asal_kabkota != akec_asal.IdKabKota)
                    OR
                    (d.Tujuan_kecamatan IS NOT NULL AND d.Tujuan_kabkota != akec_tujuan.IdKabKota)
                ORDER BY d.Created_at DESC
                LIMIT 500";

            using var cmd = new MySqlCommand(wrongMatchQuery, connection);
            using var reader = await cmd.ExecuteReaderAsync();

            var wrongMatches = new List<object>();
            while (reader.Read())
            {
                wrongMatches.Add(new
                {
                    Id = reader.GetInt32(0), // Id column
                    AsalKabKotaName = reader.IsDBNull(3) ? null : reader.GetString(3), // AsalKabKotaName
                    AsalKecamatanName = reader.IsDBNull(4) ? null : reader.GetString(4), // AsalKecamatanName
                    CorrectAsalKabKota = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5), // CorrectAsalKabKota
                    TujuanKabKotaName = reader.IsDBNull(8) ? null : reader.GetString(8), // TujuanKabKotaName
                    TujuanKecamatanName = reader.IsDBNull(9) ? null : reader.GetString(9), // TujuanKecamatanName
                    CorrectTujuanKabKota = reader.IsDBNull(10) ? (int?)null : reader.GetInt32(10), // CorrectTujuanKabKota
                    LayananName = reader.IsDBNull(11) ? null : reader.GetString(11), // LayananName
                    JasaName = reader.IsDBNull(12) ? null : reader.GetString(12) // JasaName
                });
            }
            reader.Close();
            
            if (wrongMatches.Count == 0)
            {
                Console.WriteLine("✅ No wrong location matching detected!");
                return 0;
            }

            Console.WriteLine($"🚨 Found {wrongMatches.Count} records with wrong location matching:");
            Console.WriteLine();
            
            int fixedCount = 0;
            foreach (dynamic match in wrongMatches.Take(20)) // Show first 20 for review
            {
                Console.WriteLine($"❌ Record ID {match.Id}:");
                
                if (match.AsalKecamatanName != null && match.CorrectAsalKabKota != null)
                {
                    Console.WriteLine($"  Origin: {match.AsalKecamatanName} should be in kabkota {match.CorrectAsalKabKota}, not {match.AsalKabKotaName}");
                }
                
                if (match.TujuanKecamatanName != null && match.CorrectTujuanKabKota != null)
                {
                    Console.WriteLine($"  Destination: {match.TujuanKecamatanName} should be in kabkota {match.CorrectTujuanKabKota}, not {match.TujuanKabKotaName}");
                }
                
                Console.WriteLine($"  Service: {match.JasaName} - {match.LayananName}");
                Console.WriteLine();
                
                if (!dryRun)
                {
                    // Option 1: Delete wrong record (safer)
                    const string deleteQuery = "DELETE FROM data_ongkir WHERE Id = @id";
                    using var deleteCmd = new MySqlCommand(deleteQuery, connection);
                    deleteCmd.Parameters.AddWithValue("@id", match.Id);
                    await deleteCmd.ExecuteNonQueryAsync();
                    
                    Console.WriteLine($"    🗑️ Deleted wrong record ID: {match.Id}");
                    fixedCount++;
                }
            }
            
            if (wrongMatches.Count > 20)
            {
                Console.WriteLine($"... dan {wrongMatches.Count - 20} record lainnya dengan masalah serupa");
                
                if (!dryRun)
                {
                    // Delete the remaining wrong matches
                    foreach (dynamic match in wrongMatches.Skip(20))
                    {
                        const string deleteQuery = "DELETE FROM data_ongkir WHERE Id = @id";
                        using var deleteCmd = new MySqlCommand(deleteQuery, connection);
                        deleteCmd.Parameters.AddWithValue("@id", match.Id);
                        await deleteCmd.ExecuteNonQueryAsync();
                        fixedCount++;
                    }
                    
                    Console.WriteLine($"🗑️ Deleted {fixedCount - 20} additional wrong records");
                }
            }

            if (dryRun)
            {
                Console.WriteLine($"\n📊 ANALYSIS SUMMARY: Found {wrongMatches.Count} records with wrong location matching.");
                Console.WriteLine("💡 Run with dryRun=false to delete these wrong records.");
            }
            else
            {
                Console.WriteLine($"\n✅ CLEANUP COMPLETE: Fixed {fixedCount} wrong location matching records.");
            }

            return dryRun ? wrongMatches.Count : fixedCount;
        }
    }
}
