using Newtonsoft.Json;

namespace KLIKRESIONGKIR.Models
{
    public class AppConfig
    {
        [JsonProperty("database")]
        public DatabaseConfig? Database { get; set; }

        [JsonProperty("klikresi")]
        public KlikResiConfig? KlikResi { get; set; }
    }

    public class DatabaseConfig
    {
        [JsonProperty("server")]
        public string? Server { get; set; }

        [JsonProperty("port")]
        public int Port { get; set; }

        [JsonProperty("database")]
        public string? Database { get; set; }

        [JsonProperty("username")]
        public string? Username { get; set; }

        [JsonProperty("password")]
        public string? Password { get; set; }

        public string GetConnectionString()
        {
            return $"Server={Server};Port={Port};Database={Database};Uid={Username};Pwd={Password};";
        }
    }

    public class KlikResiConfig
    {
        [JsonProperty("api_key")]
        public string? ApiKey { get; set; }

        [JsonProperty("base_url")]
        public string? BaseUrl { get; set; }
    }

    public class RouteConfig
    {
        [JsonProperty("routes")]
        public List<Route>? Routes { get; set; }

        [JsonProperty("weights")]
        public List<int>? Weights { get; set; }
    }

    public class Route
    {
        [JsonProperty("origin")]
        public string? Origin { get; set; }

        [JsonProperty("destination")]
        public string? Destination { get; set; }
    }

    public class DatabaseLocation
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? FullName { get; set; }
        public int? IdKabKota { get; set; }
        public int? IdKecamatan { get; set; }
        public string? IdDesa { get; set; }
    }

    public class ProcessingTracker
    {
        public int TotalRoutes { get; set; }
        public int ProcessedRoutes { get; set; }
        public int SuccessfulRoutes { get; set; }
        public int SkippedRoutes { get; set; }
        public int TotalPricingRecords { get; set; }
        public int SavedRecords { get; set; }
        public int DuplicateRecords { get; set; }
        public int UpdatedRecords { get; set; }
        public int EnrichedRecords { get; set; }
        public int FailedRecords { get; set; }
        public List<string> LocationNotFoundErrors { get; set; } = new();
        public List<string> ApiErrors { get; set; } = new();
        public List<string> DatabaseErrors { get; set; } = new();
        public List<string> DuplicateDetails { get; set; } = new();
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        
        public TimeSpan TotalProcessingTime => EndTime - StartTime;
        public double SuccessRate => TotalRoutes > 0 ? (double)SuccessfulRoutes / TotalRoutes * 100 : 0;
        public double SaveRate => TotalPricingRecords > 0 ? (double)SavedRecords / TotalPricingRecords * 100 : 0;
    }

    public enum ApiErrorType
    {
        Fatal,          // 403 Balance habis - Stop processing
        Recoverable,    // 401, 400, network - Retry dengan timeout
        Unknown         // Other errors - Retry dengan caution
    }

    public class ApiErrorResult
    {
        public ApiErrorType ErrorType { get; set; }
        public int StatusCode { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
        public string? ResponseContent { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string RouteInfo { get; set; } = string.Empty;
    }

    public class DataOperationResult
    {
        public bool Success { get; set; }
        public bool WasDuplicate { get; set; }
        public bool WasUpdated { get; set; }
        public bool WasEnriched { get; set; }
        public string DetailMessage { get; set; } = string.Empty;
        public string? EnrichmentDetails { get; set; }
        public string? ErrorMessage { get; set; }
    }
}
