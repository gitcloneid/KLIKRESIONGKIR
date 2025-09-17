using KLIKRESIONGKIR.Models;
using KLIKRESIONGKIR.Services;
using Newtonsoft.Json;

namespace KLIKRESIONGKIR
{
    class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("=== KlikResi Ongkir Data Collector ===");
            Console.WriteLine();

            // Handle command line arguments
            if (args.Length > 0)
            {
                switch (args[0])
                {
                    case "--verify-locations":
                        await DataVerificationTool.RunInteractiveAsync();
                        return;
                        
                    case "--cleanup-duplicates":
                        await RunDuplicateCleanupAsync(args.Length > 1 && args[1] == "--execute");
                        return;
                        
                    case "--fix-wrong-matching":
                        await RunWrongLocationMatchingFixAsync(args.Length > 1 && args[1] == "--execute");
                        return;
                                     
                    default:
                        Console.WriteLine($"Unknown argument: {args[0]}");
                        Console.WriteLine("Available options:");
                        Console.WriteLine("  --verify-locations           : Run data verification tools");
                        Console.WriteLine("  --cleanup-duplicates         : Analyze duplicate data (dry run)");
                        Console.WriteLine("  --cleanup-duplicates --execute : Actually delete duplicate data");
                        Console.WriteLine("  --fix-wrong-matching         : Analyze wrong location matching (dry run)");
                        Console.WriteLine("  --fix-wrong-matching --execute : Fix wrong location matching");
                        return;
                }
            }

            var tracker = new ProcessingTracker
            {
                StartTime = DateTime.Now
            };

            try
            {
                var appConfig = await LoadAppConfigAsync();
                if (appConfig == null) return;

                var routeConfig = await LoadRouteConfigAsync();
                if (routeConfig == null) return;

                // Initialize tracker with route information
                tracker.TotalRoutes = routeConfig.Routes?.Count ?? 0;
                
                Console.WriteLine($"📄 Loaded {tracker.TotalRoutes} routes from routes.json");
                Console.WriteLine($"⚖️ Weights to process: [{string.Join(", ", routeConfig.Weights ?? new List<int>())}]");
                Console.WriteLine($"📦 Total route-weight combinations: {tracker.TotalRoutes * (routeConfig.Weights?.Count ?? 0)}");
                Console.WriteLine();

                var dbService = new DatabaseService(appConfig.Database.GetConnectionString());
                var apiService = new KlikResiService(appConfig.KlikResi.BaseUrl, appConfig.KlikResi.ApiKey);

                Console.WriteLine("Testing database connection...");
                if (!await dbService.TestConnectionAsync())
                {
                    Console.WriteLine("Database connection failed. Please check your configuration.");
                    return;
                }
                Console.WriteLine("✓ Database connection successful");
                Console.WriteLine();

                // Process routes with comprehensive tracking
                await ProcessRoutesWithTrackingAsync(dbService, apiService, routeConfig, tracker);

                // Generate final summary report
                await GenerateFinalSummaryAsync(tracker);
            }
            catch (Exception ex)
            {
                tracker.ApiErrors.Add($"Application fatal error: {ex.Message}");
                Console.WriteLine($"❌ Application error: {ex.Message}");
                Console.WriteLine($"Stack trace: {ex.StackTrace}");
            }
            finally
            {
                tracker.EndTime = DateTime.Now;
            }

            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
        }

        private static async Task<AppConfig> LoadAppConfigAsync()
        {
            try
            {
                var configPath = "appsettings.json";
                if (!File.Exists(configPath))
                {
                    Console.WriteLine($"Configuration file not found: {configPath}");
                    return null;
                }

                var json = await File.ReadAllTextAsync(configPath);
                var config = JsonConvert.DeserializeObject<AppConfig>(json);

                if (config.KlikResi.ApiKey == "YOUR-API-KEY-HERE")
                {
                    Console.WriteLine("Please update your API key in appsettings.json");
                    return null;
                }

                return config;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading app configuration: {ex.Message}");
                return null;
            }
        }

        private static async Task<RouteConfig> LoadRouteConfigAsync()
        {
            try
            {
                var routePath = "routes.json";
                if (!File.Exists(routePath))
                {
                    Console.WriteLine($"Route configuration file not found: {routePath}");
                    return null;
                }

                var json = await File.ReadAllTextAsync(routePath);
                var config = JsonConvert.DeserializeObject<RouteConfig>(json);
                return config;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading route configuration: {ex.Message}");
                return null;
            }
        }

        private static async Task ProcessRoutesAsync(DatabaseService dbService, KlikResiService apiService, RouteConfig routeConfig)
        {
            int totalRoutes = routeConfig.Routes.Count * routeConfig.Weights.Count;
            int currentRoute = 0;

            Console.WriteLine($"Processing {totalRoutes} route-weight combinations...");
            Console.WriteLine();

            foreach (var route in routeConfig.Routes)
            {
                Console.WriteLine($"Processing route: {route.Origin} -> {route.Destination}");

                // mencocokan data kecamatan dengan api
                var originLocation = await dbService.FindLocationByNameAsync(ExtractLocationName(route.Origin));
                var destLocation = await dbService.FindLocationByNameAsync(ExtractLocationName(route.Destination));

                if (originLocation == null)
                {
                    Console.WriteLine($"⚠️ Origin location not found in database: {route.Origin}");
                    continue;
                }

                if (destLocation == null)
                {
                    Console.WriteLine($"⚠️ Destination location not found in database: {route.Destination}");
                    continue;
                }

                Console.WriteLine($"✓ Origin matched: {originLocation.FullName}");
                Console.WriteLine($"✓ Destination matched: {destLocation.FullName}");

                foreach (var weight in routeConfig.Weights)
                {
                    currentRoute++;
                    Console.WriteLine($"\n[{currentRoute}/{totalRoutes}] Processing weight: {weight}kg");

                    try
                    {
                        // panngil api
                        var (apiResponse, apiError) = await apiService.GetRatesAsync(route.Origin, route.Destination, weight);
                        if (apiResponse?.Data?.Pricing == null)
                        {
                            Console.WriteLine("❌ No pricing data received from API");
                            continue;
                        }

                        Console.WriteLine($"✓ Received {apiResponse.Data.Pricing.Count} pricing options");

                        // proses harga loop
                        foreach (var pricing in apiResponse.Data.Pricing)
                        {
                            await ProcessPricingDataAsync(dbService, originLocation, destLocation, weight, pricing);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"❌ Error processing route: {ex.Message}");
                    }

                    // delay per req
                    await Task.Delay(1000);
                }

                Console.WriteLine($"✓ Completed route: {route.Origin} -> {route.Destination}");
                Console.WriteLine();
            }
        }

        private static async Task ProcessPricingDataAsync(
            DatabaseService dbService,
            DatabaseLocation origin,
            DatabaseLocation destination,
            int weight,
            PricingInfo pricing)
        {
            try
            {
                var courierId = await dbService.InsertOrGetJasaPengirimanAsync(pricing.CourierCode, pricing.CourierName);
                var serviceId = await dbService.InsertOrGetJenisLayananAsync(pricing.Service, courierId);
                var result = await dbService.InsertDataOngkirAsync(
                    origin, destination, weight, serviceId, pricing.Price, pricing.Duration
                );

                if (result.Success)
                {
                    Console.WriteLine($"  ✓ Saved: {pricing.CourierName} - {pricing.Service} - Rp{pricing.Price:N0}");
                }
                else
                {
                    Console.WriteLine($"  ❌ Failed to save: {pricing.CourierName} - {pricing.Service}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  ❌ Error processing pricing data: {ex.Message}");
            }
        }

        private static async Task ProcessRoutesWithTrackingAsync(
            DatabaseService dbService, 
            KlikResiService apiService, 
            RouteConfig routeConfig, 
            ProcessingTracker tracker)
        {
            int totalCombinations = routeConfig.Routes.Count * routeConfig.Weights.Count;
            int currentCombination = 0;

            Console.WriteLine($"📦 Processing {totalCombinations} route-weight combinations...");
            Console.WriteLine($"🗓️ Start time: {tracker.StartTime:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine();

            for (int routeIndex = 0; routeIndex < routeConfig.Routes.Count; routeIndex++)
            {
                var route = routeConfig.Routes[routeIndex];
                tracker.ProcessedRoutes++;
                
                Console.WriteLine($"🗺️ [{routeIndex + 1}/{routeConfig.Routes.Count}] Processing route: {route.Origin} -> {route.Destination}");

                // Location matching with error tracking
                var originLocation = await dbService.FindLocationByNameAsync(ExtractLocationName(route.Origin));
                var destLocation = await dbService.FindLocationByNameAsync(ExtractLocationName(route.Destination));

                if (originLocation == null)
                {
                    var error = $"Origin location not found: {route.Origin}";
                    tracker.LocationNotFoundErrors.Add(error);
                    Console.WriteLine($"⚠️ {error}");
                    tracker.SkippedRoutes++;
                    continue;
                }

                if (destLocation == null)
                {
                    var error = $"Destination location not found: {route.Destination}";
                    tracker.LocationNotFoundErrors.Add(error);
                    Console.WriteLine($"⚠️ {error}");
                    tracker.SkippedRoutes++;
                    continue;
                }

                Console.WriteLine($"✓ Origin matched: {originLocation.FullName}");
                Console.WriteLine($"✓ Destination matched: {destLocation.FullName}");

                bool routeHasSuccess = false;
                
                foreach (var weight in routeConfig.Weights)
                {
                    currentCombination++;
                    Console.WriteLine($"\n📦 [{currentCombination}/{totalCombinations}] Processing weight: {weight}kg");

                    try
                    {
                        // API call with smart error handling
                        var (apiResponse, apiError) = await apiService.GetRatesAsync(route.Origin, route.Destination, weight);
                        
                        // Handle fatal errors - stop processing immediately
                        if (apiError != null && apiError.ErrorType == ApiErrorType.Fatal)
                        {
                            var fatalError = $"FATAL ERROR: {apiError.ErrorMessage} (Route: {apiError.RouteInfo})";
                            tracker.ApiErrors.Add(fatalError);
                            Console.WriteLine($"💀 {fatalError}");
                            Console.WriteLine($"🛑 Stopping all processing due to fatal error.");
                            
                            // Generate emergency report and exit
                            tracker.EndTime = DateTime.Now;
                            await GenerateEmergencyReportAsync(tracker, apiError, currentCombination, totalCombinations);
                            return;
                        }
                        
                        // Handle recoverable errors or timeouts
                        if (apiError != null)
                        {
                            var recoverableError = $"Recoverable error: {apiError.ErrorMessage} (Route: {apiError.RouteInfo})";
                            tracker.ApiErrors.Add(recoverableError);
                            Console.WriteLine($"⚠️ {recoverableError}");
                            continue;
                        }
                        
                        if (apiResponse?.Data?.Pricing == null)
                        {
                            var error = $"No pricing data received for {route.Origin} -> {route.Destination} ({weight}kg)";
                            tracker.ApiErrors.Add(error);
                            Console.WriteLine($"❌ {error}");
                            continue;
                        }

                        Console.WriteLine($"✓ Received {apiResponse.Data.Pricing.Count} pricing options");
                        tracker.TotalPricingRecords += apiResponse.Data.Pricing.Count;

                        // Process pricing with detailed tracking
                        foreach (var pricing in apiResponse.Data.Pricing)
                        {
                            var result = await ProcessPricingDataWithTrackingAsync(
                                dbService, originLocation, destLocation, weight, pricing, tracker, route.Origin, route.Destination);
                            
                            if (result.Success)
                            {
                                routeHasSuccess = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        var error = $"Error processing {route.Origin} -> {route.Destination} ({weight}kg): {ex.Message}";
                        tracker.ApiErrors.Add(error);
                        Console.WriteLine($"❌ {error}");
                    }

                    // Rate limiting delay
                    await Task.Delay(1000);
                    
                    // Progress update every 10 combinations
                    if (currentCombination % 10 == 0)
                    {
                        var progress = (double)currentCombination / totalCombinations * 100;
                        var elapsed = DateTime.Now - tracker.StartTime;
                        var eta = elapsed.TotalSeconds > 0 ? 
                            TimeSpan.FromSeconds((totalCombinations - currentCombination) * (elapsed.TotalSeconds / currentCombination)) : 
                            TimeSpan.Zero;
                            
                        Console.WriteLine($"📈 Progress: {progress:F1}% | ETA: {eta:hh\\:mm\\:ss} | Saved: {tracker.SavedRecords} | Duplicates: {tracker.DuplicateRecords}");
                    }
                }
                
                if (routeHasSuccess)
                {
                    tracker.SuccessfulRoutes++;
                }

                Console.WriteLine($"✓ Completed route: {route.Origin} -> {route.Destination}");
                Console.WriteLine();
            }
        }

        private static async Task<DataOperationResult> ProcessPricingDataWithTrackingAsync(
            DatabaseService dbService,
            DatabaseLocation origin,
            DatabaseLocation destination,
            int weight,
            PricingInfo pricing,
            ProcessingTracker tracker,
            string originalOriginInput = null,
            string originalDestinationInput = null)
        {
            try
            {
                var courierId = await dbService.InsertOrGetJasaPengirimanAsync(pricing.CourierCode, pricing.CourierName);
                var serviceId = await dbService.InsertOrGetJenisLayananAsync(pricing.Service, courierId);
                var result = await dbService.InsertDataOngkirAsync(
                    origin, destination, weight, serviceId, pricing.Price, pricing.Duration,
                    updateIfExists: false, originalOriginInput, originalDestinationInput
                );

                // Track results
                if (result.Success)
                {
                    if (result.WasDuplicate)
                    {
                        if (result.WasEnriched)
                        {
                            tracker.EnrichedRecords++;
                            Console.WriteLine($"🎆 Enriched: {pricing.CourierName} - {pricing.Service} - Rp{pricing.Price:N0} ({result.EnrichmentDetails})");
                        }
                        else if (result.WasUpdated)
                        {
                            tracker.UpdatedRecords++;
                            Console.WriteLine($"🔄 Updated: {pricing.CourierName} - {pricing.Service} - Rp{pricing.Price:N0}");
                        }
                        else
                        {
                            tracker.DuplicateRecords++;
                            tracker.DuplicateDetails.Add($"{pricing.CourierName} - {pricing.Service} - Rp{pricing.Price:N0} ({result.DetailMessage})");
                            Console.WriteLine($"⚠️ Duplicate: {pricing.CourierName} - {pricing.Service} - Rp{pricing.Price:N0}");
                        }
                    }
                    else
                    {
                        tracker.SavedRecords++;
                        Console.WriteLine($"✓ Saved: {pricing.CourierName} - {pricing.Service} - Rp{pricing.Price:N0}");
                    }
                }
                else
                {
                    tracker.FailedRecords++;
                    var error = $"Failed to save {pricing.CourierName} - {pricing.Service}: {result.ErrorMessage ?? result.DetailMessage}";
                    tracker.DatabaseErrors.Add(error);
                    Console.WriteLine($"❌ {error}");
                }

                return result;
            }
            catch (Exception ex)
            {
                tracker.FailedRecords++;
                var error = $"Exception processing {pricing.CourierName} - {pricing.Service}: {ex.Message}";
                tracker.DatabaseErrors.Add(error);
                Console.WriteLine($"❌ {error}");
                
                return new DataOperationResult { Success = false, ErrorMessage = ex.Message };
            }
        }

        private static async Task GenerateFinalSummaryAsync(ProcessingTracker tracker)
        {
            Console.WriteLine();
            Console.WriteLine("=" + new string('=', 80));
            Console.WriteLine("📊 COMPREHENSIVE PROCESSING SUMMARY");
            Console.WriteLine("=" + new string('=', 80));
            
            // Time statistics
            Console.WriteLine($"⏱️ Processing Time: {tracker.TotalProcessingTime:hh\\:mm\\:ss}");
            Console.WriteLine($"🗓️ Started: {tracker.StartTime:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine($"🏁 Finished: {tracker.EndTime:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine();
            
            // Route statistics
            Console.WriteLine("🗺️ ROUTE PROCESSING:");
            Console.WriteLine($"  Total Routes: {tracker.TotalRoutes}");
            Console.WriteLine($"  Processed: {tracker.ProcessedRoutes}");
            Console.WriteLine($"  Successful: {tracker.SuccessfulRoutes} ({tracker.SuccessRate:F1}%)");
            Console.WriteLine($"  Skipped: {tracker.SkippedRoutes}");
            Console.WriteLine();
            
            // Data statistics
            Console.WriteLine("📦 DATA PROCESSING:");
            Console.WriteLine($"  Total Pricing Records: {tracker.TotalPricingRecords}");
            Console.WriteLine($"  Successfully Saved: {tracker.SavedRecords} ({tracker.SaveRate:F1}%)");
            Console.WriteLine($"  Duplicates Found: {tracker.DuplicateRecords}");
            Console.WriteLine($"  Records Updated: {tracker.UpdatedRecords}");
            Console.WriteLine($"  Records Enriched: {tracker.EnrichedRecords}");
            Console.WriteLine($"  Failed to Save: {tracker.FailedRecords}");
            Console.WriteLine();
            
            // Error summary
            if (tracker.LocationNotFoundErrors.Count > 0)
            {
                Console.WriteLine($"📍 LOCATION ERRORS ({tracker.LocationNotFoundErrors.Count}):");
                foreach (var error in tracker.LocationNotFoundErrors.Take(10))
                {
                    Console.WriteLine($"  ❌ {error}");
                }
                if (tracker.LocationNotFoundErrors.Count > 10)
                    Console.WriteLine($"  ... and {tracker.LocationNotFoundErrors.Count - 10} more location errors");
                Console.WriteLine();
            }
            
            if (tracker.ApiErrors.Count > 0)
            {
                Console.WriteLine($"🔌 API ERRORS ({tracker.ApiErrors.Count}):");
                foreach (var error in tracker.ApiErrors.Take(10))
                {
                    Console.WriteLine($"  ❌ {error}");
                }
                if (tracker.ApiErrors.Count > 10)
                    Console.WriteLine($"  ... and {tracker.ApiErrors.Count - 10} more API errors");
                Console.WriteLine();
            }
            
            if (tracker.DatabaseErrors.Count > 0)
            {
                Console.WriteLine($"💾 DATABASE ERRORS ({tracker.DatabaseErrors.Count}):");
                foreach (var error in tracker.DatabaseErrors.Take(10))
                {
                    Console.WriteLine($"  ❌ {error}");
                }
                if (tracker.DatabaseErrors.Count > 10)
                    Console.WriteLine($"  ... and {tracker.DatabaseErrors.Count - 10} more database errors");
                Console.WriteLine();
            }
            
            // Duplicate details (first 20)
            if (tracker.DuplicateRecords > 0)
            {
                Console.WriteLine($"🔁 DUPLICATE DETAILS (showing first 20 of {tracker.DuplicateRecords}):");
                foreach (var duplicate in tracker.DuplicateDetails.Take(20))
                {
                    Console.WriteLine($"  ⚠️ {duplicate}");
                }
                if (tracker.DuplicateDetails.Count > 20)
                    Console.WriteLine($"  ... and {tracker.DuplicateDetails.Count - 20} more duplicates");
                Console.WriteLine();
            }
            
            // Performance metrics
            if (tracker.TotalProcessingTime.TotalSeconds > 0)
            {
                var recordsPerSecond = tracker.TotalPricingRecords / tracker.TotalProcessingTime.TotalSeconds;
                var routesPerMinute = tracker.ProcessedRoutes / tracker.TotalProcessingTime.TotalMinutes;
                
                Console.WriteLine("📈 PERFORMANCE METRICS:");
                Console.WriteLine($"  Records/second: {recordsPerSecond:F2}");
                Console.WriteLine($"  Routes/minute: {routesPerMinute:F2}");
                Console.WriteLine();
            }
            
            // Final status
            var overallSuccess = tracker.FailedRecords == 0 && tracker.LocationNotFoundErrors.Count == 0;
            var statusIcon = overallSuccess ? "✅" : tracker.SavedRecords > 0 ? "⚠️" : "❌";
            var statusText = overallSuccess ? "FULLY SUCCESSFUL" : 
                           tracker.SavedRecords > 0 ? "PARTIALLY SUCCESSFUL" : "FAILED";
            
            Console.WriteLine($"{statusIcon} FINAL STATUS: {statusText}");
            Console.WriteLine("=" + new string('=', 80));
        }

        private static async Task GenerateEmergencyReportAsync(
            ProcessingTracker tracker, 
            ApiErrorResult fatalError, 
            int processedCombinations, 
            int totalCombinations)
        {
            Console.WriteLine();
            Console.WriteLine("=" + new string('=', 80));
            Console.WriteLine("🆘 EMERGENCY PROCESSING REPORT - STOPPED DUE TO FATAL ERROR");
            Console.WriteLine("=" + new string('=', 80));
            
            // Fatal error details
            Console.WriteLine($"💀 FATAL ERROR DETAILS:");
            Console.WriteLine($"  Error Type: {fatalError.ErrorType}");
            Console.WriteLine($"  Status Code: {fatalError.StatusCode}");
            Console.WriteLine($"  Error Message: {fatalError.ErrorMessage}");
            Console.WriteLine($"  Route Info: {fatalError.RouteInfo}");
            Console.WriteLine($"  Timestamp: {fatalError.Timestamp:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrEmpty(fatalError.ResponseContent))
            {
                var content = fatalError.ResponseContent.Length > 200 ? 
                    fatalError.ResponseContent.Substring(0, 200) + "..." : 
                    fatalError.ResponseContent;
                Console.WriteLine($"  Response Content: {content}");
            }
            Console.WriteLine();
            
            // Processing progress
            var progress = totalCombinations > 0 ? (double)processedCombinations / totalCombinations * 100 : 0;
            Console.WriteLine($"📊 PROCESSING PROGRESS BEFORE STOP:");
            Console.WriteLine($"  Completed: {processedCombinations}/{totalCombinations} combinations ({progress:F1}%)");
            Console.WriteLine($"  Processing Time: {tracker.TotalProcessingTime:hh\\:mm\\:ss}");
            Console.WriteLine();
            
            // Data collected so far
            Console.WriteLine("📦 DATA COLLECTED BEFORE ERROR:");
            Console.WriteLine($"  Routes Processed: {tracker.ProcessedRoutes}/{tracker.TotalRoutes}");
            Console.WriteLine($"  Pricing Records Retrieved: {tracker.TotalPricingRecords}");
            Console.WriteLine($"  Successfully Saved: {tracker.SavedRecords}");
            Console.WriteLine($"  Duplicates Found: {tracker.DuplicateRecords}");
            Console.WriteLine($"  Records Updated: {tracker.UpdatedRecords}");
            Console.WriteLine($"  Records Enriched: {tracker.EnrichedRecords}");
            Console.WriteLine($"  Failed Records: {tracker.FailedRecords}");
            Console.WriteLine();
            
            // Error summary
            var totalErrors = tracker.LocationNotFoundErrors.Count + tracker.ApiErrors.Count + tracker.DatabaseErrors.Count;
            Console.WriteLine($"⚠️ ERROR SUMMARY ({totalErrors} total errors):");
            Console.WriteLine($"  Location Errors: {tracker.LocationNotFoundErrors.Count}");
            Console.WriteLine($"  API Errors: {tracker.ApiErrors.Count}");
            Console.WriteLine($"  Database Errors: {tracker.DatabaseErrors.Count}");
            Console.WriteLine();
            
            // Recommendations
            Console.WriteLine("💡 RECOMMENDED ACTIONS:");
            if (fatalError.StatusCode == 403 && fatalError.ErrorMessage.Contains("balance"))
            {
                Console.WriteLine("  • Top up your KlikResi API balance to continue processing");
                Console.WriteLine("  • The program can be restarted after balance top-up");
                Console.WriteLine("  • Duplicate detection will prevent re-processing existing data");
            }
            else if (fatalError.StatusCode == 401)
            {
                Console.WriteLine("  • Check and update your API key in appsettings.json");
                Console.WriteLine("  • Verify API key permissions with KlikResi support");
            }
            else
            {
                Console.WriteLine("  • Contact KlikResi support for assistance with this error");
                Console.WriteLine("  • Check network connectivity and try again later");
            }
            Console.WriteLine("  • All successfully processed data has been saved to database");
            Console.WriteLine("  • Processing can be resumed from where it left off");
            Console.WriteLine();
            
            // Save progress to file
            try
            {
                var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var reportPath = $"emergency_report_{timestamp}.json";
                var reportData = new
                {
                    FatalError = fatalError,
                    ProcessingStats = new
                    {
                        ProcessedCombinations = processedCombinations,
                        TotalCombinations = totalCombinations,
                        Progress = progress,
                        ProcessingTime = tracker.TotalProcessingTime.ToString()
                    },
                    DataStats = new
                    {
                        tracker.TotalPricingRecords,
                        tracker.SavedRecords,
                        tracker.DuplicateRecords,
                        tracker.UpdatedRecords,
                        tracker.EnrichedRecords,
                        tracker.FailedRecords
                    },
                    Errors = new
                    {
                        LocationErrors = tracker.LocationNotFoundErrors,
                        ApiErrors = tracker.ApiErrors,
                        DatabaseErrors = tracker.DatabaseErrors
                    },
                    Timestamp = DateTime.Now
                };
                
                var json = JsonConvert.SerializeObject(reportData, Formatting.Indented);
                await File.WriteAllTextAsync(reportPath, json);
                
                Console.WriteLine($"💾 EMERGENCY REPORT SAVED: {reportPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Failed to save emergency report: {ex.Message}");
            }
            
            Console.WriteLine();
            Console.WriteLine("🛑 PROCESSING TERMINATED DUE TO FATAL ERROR");
            Console.WriteLine("=" + new string('=', 80));
        }

        private static string ExtractLocationName(string fullLocationName)
        {
            var parts = fullLocationName.Split(',');
            return parts[0].Trim();
        }
        
        /// <summary>
        /// Run duplicate cleanup tool
        /// </summary>
        private static async Task RunDuplicateCleanupAsync(bool execute = false)
        {
            Console.WriteLine($"🧹 === DUPLICATE DATA CLEANUP {(execute ? "(EXECUTING)" : "(DRY RUN)")} ===\n");
            
            var appConfig = await LoadAppConfigAsync();
            if (appConfig == null) return;
            
            var dbService = new DatabaseService(appConfig.Database.GetConnectionString());
            
            if (!await dbService.TestConnectionAsync())
            {
                Console.WriteLine("❌ Database connection failed!");
                return;
            }
            
            // Run cleanup
            var deletedCount = await dbService.CleanDuplicateDataAsync(dryRun: !execute);
            
            if (!execute && deletedCount > 0)
            {
                Console.WriteLine($"\n💡 To actually delete {deletedCount} duplicate records, run:");
                Console.WriteLine("   KLIKRESIONGKIR.exe --cleanup-duplicates --execute");
            }
            
            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
        }
        
        /// <summary>
        /// Run wrong location matching fix tool
        /// </summary>
        private static async Task RunWrongLocationMatchingFixAsync(bool execute = false)
        {
            Console.WriteLine($"🔧 === WRONG LOCATION MATCHING FIX {(execute ? "(EXECUTING)" : "(ANALYSIS)")} ===\n");
            
            var appConfig = await LoadAppConfigAsync();
            if (appConfig == null) return;
            
            var dbService = new DatabaseService(appConfig.Database.GetConnectionString());
            
            if (!await dbService.TestConnectionAsync())
            {
                Console.WriteLine("❌ Database connection failed!");
                return;
            }
            
            // Run fix
            var fixedCount = await dbService.AnalyzeAndFixWrongLocationMatchingAsync(dryRun: !execute);
            
            if (!execute && fixedCount > 0)
            {
                Console.WriteLine($"\n💡 To actually fix {fixedCount} wrong location matching records, run:");
                Console.WriteLine("   KLIKRESIONGKIR.exe --fix-wrong-matching --execute");
            }
            
            Console.WriteLine("\nPress any key to exit...");
            Console.ReadKey();
        }
    }
}
