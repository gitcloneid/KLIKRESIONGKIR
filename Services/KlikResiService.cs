using RestSharp;
using Newtonsoft.Json;
using KLIKRESIONGKIR.Models;

namespace KLIKRESIONGKIR.Services
{
    public class KlikResiService
    {
        private readonly RestClient _client;
        private readonly string _apiKey;

        public KlikResiService(string baseUrl, string apiKey)
        {
            _client = new RestClient(baseUrl);
            _apiKey = apiKey;
        }

        public async Task<(KlikResiResponse? response, ApiErrorResult? error)> GetRatesAsync(string origin, string destination, int weight)
        {
            return await GetRatesWithTimeoutRetryAsync(origin, destination, weight, TimeSpan.FromMinutes(2));
        }

        private async Task<(KlikResiResponse? response, ApiErrorResult? error)> GetRatesWithTimeoutRetryAsync(
            string origin, string destination, int weight, TimeSpan timeout)
        {
            var startTime = DateTime.Now;
            var routeInfo = $"{origin} -> {destination} ({weight}kg)";
            int attempt = 1;
            
            while (DateTime.Now - startTime < timeout)
            {
                try
                {
                    Console.WriteLine($"🚀 API Request Attempt {attempt}: {routeInfo}");
                    
                    var (response, errorResult) = await ExecuteSingleApiRequestWithErrorCategoryAsync(origin, destination, weight, attempt, routeInfo);
                    
                    if (response != null)
                    {
                        Console.WriteLine($"✅ API request successful on attempt {attempt}");
                        return (response, null);
                    }
                    
                    if (errorResult != null)
                    {
                        // Handle fatal errors - stop immediately
                        if (errorResult.ErrorType == ApiErrorType.Fatal)
                        {
                            Console.WriteLine($"💀 FATAL ERROR detected: {errorResult.ErrorMessage}");
                            Console.WriteLine($"🛑 Stopping processing due to fatal error (e.g., balance empty)");
                            return (null, errorResult);
                        }
                        
                        // Handle recoverable errors - continue with delay
                        if (errorResult.ErrorType == ApiErrorType.Recoverable)
                        {
                            var remainingTime = timeout - (DateTime.Now - startTime);
                            if (remainingTime.TotalSeconds > 10) // Only continue if enough time left
                            {
                                var delay = Math.Min(5000, (int)remainingTime.TotalMilliseconds / 4); // Progressive delay
                                Console.WriteLine($"🔄 Recoverable error, retrying in {delay}ms. Time remaining: {remainingTime:mm\\:ss}");
                                await Task.Delay(delay);
                                attempt++;
                                continue;
                            }
                        }
                    }
                    
                    // If no specific error or unknown error, use shorter delay
                    var shortDelay = Math.Min(2000, attempt * 500);
                    Console.WriteLine($"⏳ Retrying in {shortDelay}ms... (Attempt {attempt + 1})");
                    await Task.Delay(shortDelay);
                    attempt++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Exception on attempt {attempt}: {ex.Message}");
                    
                    var remainingTime = timeout - (DateTime.Now - startTime);
                    if (remainingTime.TotalSeconds > 5)
                    {
                        await Task.Delay(2000);
                        attempt++;
                        continue;
                    }
                    break;
                }
            }
            
            // Timeout reached
            var timeoutError = new ApiErrorResult
            {
                ErrorType = ApiErrorType.Recoverable,
                StatusCode = 0,
                ErrorMessage = $"Timeout reached after {timeout.TotalMinutes:F1} minutes",
                RouteInfo = routeInfo,
                Timestamp = DateTime.Now
            };
            
            Console.WriteLine($"⏰ TIMEOUT: Unable to get data for {routeInfo} after {timeout.TotalMinutes:F1} minutes");
            return (null, timeoutError);
        }

        private async Task<KlikResiResponse> GetRatesWithRetryAsync(string origin, string destination, int weight, int maxRetries)
        {
            var retryDelays = new[] { 1000, 2000, 5000 }; // delays
            
            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    Console.WriteLine($"🚀 API Request Attempt {attempt}/{maxRetries}: {origin} -> {destination} ({weight}kg)");
                    
                    var result = await ExecuteSingleApiRequestAsync(origin, destination, weight, attempt);
                    
                    if (result != null)
                    {
                        Console.WriteLine($"✅ API request successful on attempt {attempt}");
                        return result;
                    }
                    
                    if (attempt < maxRetries)
                    {
                        var delay = retryDelays[Math.Min(attempt - 1, retryDelays.Length - 1)];
                        Console.WriteLine($"⏳ Retrying in {delay}ms... (Attempt {attempt + 1}/{maxRetries})");
                        await Task.Delay(delay);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Exception on attempt {attempt}: {ex.Message}");
                    
                    if (attempt == maxRetries)
                    {
                        Console.WriteLine($"❌ All {maxRetries} attempts failed for: {origin} -> {destination}");
                        return null;
                    }
                    
                    var delay = retryDelays[Math.Min(attempt - 1, retryDelays.Length - 1)];
                    Console.WriteLine($"⏳ Retrying in {delay}ms after exception... (Attempt {attempt + 1}/{maxRetries})");
                    await Task.Delay(delay);
                }
            }
            
            return null;
        }

        private async Task<(KlikResiResponse? response, ApiErrorResult? error)> ExecuteSingleApiRequestWithErrorCategoryAsync(
            string origin, string destination, int weight, int attemptNumber, string routeInfo)
        {
            var request = new RestRequest("api/rates", Method.Post);
            
            request.AddHeader("x-api-key", _apiKey);
            request.AddHeader("Content-Type", "application/json");
            request.AddHeader("User-Agent", "KlikResiOngkirCollector/1.0");

            var requestData = new KlikResiRequest
            {
                Origin = origin,
                Destination = destination,
                Weight = weight
            };

            var json = JsonConvert.SerializeObject(requestData);
            request.AddJsonBody(json);

            if (attemptNumber == 1)
            {
                Console.WriteLine($"  📋 Request Details:");
                Console.WriteLine($"    URL: {_client.Options.BaseUrl}{request.Resource}");
                Console.WriteLine($"    Method: {request.Method}");
                Console.WriteLine($"    API Key: {_apiKey.Substring(0, Math.Min(8, _apiKey.Length))}***");
                Console.WriteLine($"    Body: {json}");
            }

            var response = await _client.ExecuteAsync(request);
            
            return await ProcessApiResponseWithCategoryAsync(response, attemptNumber, routeInfo);
        }

        private async Task<(KlikResiResponse? response, ApiErrorResult? error)> ProcessApiResponseWithCategoryAsync(
            RestResponse response, int attemptNumber, string routeInfo)
        {
            Console.WriteLine($"  📈 Response: {response.StatusCode} ({(int)response.StatusCode})");
            
            if (response.IsSuccessful)
            {
                var result = await HandleSuccessResponseAsync(response);
                return (result, null);
            }
            else
            {
                var errorResult = CategorizeApiError(response, routeInfo);
                await HandleErrorWithLogging(response, attemptNumber);
                return (null, errorResult);
            }
        }

        private ApiErrorResult CategorizeApiError(RestResponse response, string routeInfo)
        {
            var statusCode = (int)response.StatusCode;
            var errorMessage = response.ErrorMessage ?? "Unknown error";
            var content = response.Content ?? "";
            
            // Determine error type based on status code and content
            ApiErrorType errorType;
            
            switch (statusCode)
            {
                case 403:
                    // Check if it's balance empty (fatal) or other 403 error (recoverable)
                    if (content.Contains("balance is empty") || content.Contains("insufficient balance"))
                    {
                        errorType = ApiErrorType.Fatal;
                        errorMessage = "API Balance is empty - Please top up to continue";
                    }
                    else
                    {
                        errorType = ApiErrorType.Recoverable;
                        errorMessage = "Access forbidden - Check API permissions";
                    }
                    break;
                    
                case 401:
                    errorType = ApiErrorType.Recoverable;
                    errorMessage = "Unauthorized - API key may be invalid or expired";
                    break;
                    
                case 400:
                    errorType = ApiErrorType.Recoverable;
                    errorMessage = "Bad request - Invalid parameters";
                    break;
                    
                case 429:
                    errorType = ApiErrorType.Recoverable;
                    errorMessage = "Rate limit exceeded - Too many requests";
                    break;
                    
                case 500:
                case 502:
                case 503:
                case 504:
                    errorType = ApiErrorType.Recoverable;
                    errorMessage = $"Server error ({statusCode}) - Temporary issue";
                    break;
                    
                case 0:
                    errorType = ApiErrorType.Recoverable;
                    errorMessage = "Network connectivity issue";
                    break;
                    
                default:
                    errorType = ApiErrorType.Unknown;
                    errorMessage = $"HTTP {statusCode}: {errorMessage}";
                    break;
            }
            
            return new ApiErrorResult
            {
                ErrorType = errorType,
                StatusCode = statusCode,
                ErrorMessage = errorMessage,
                ResponseContent = content,
                RouteInfo = routeInfo,
                Timestamp = DateTime.Now
            };
        }

        private async Task HandleErrorWithLogging(RestResponse response, int attemptNumber)
        {
            var statusCode = (int)response.StatusCode;
            
            switch (statusCode)
            {
                case 403:
                    Console.WriteLine($"  🚫 Access Forbidden (403)");
                    if (!string.IsNullOrEmpty(response.Content))
                    {
                        if (response.Content.Contains("balance is empty"))
                        {
                            Console.WriteLine($"  💳 BALANCE EMPTY - This is a FATAL error!");
                        }
                    }
                    break;
                    
                case 401: 
                    Console.WriteLine($"  🔒 Authentication failed - Invalid API key");
                    break;
                    
                case 400:
                    Console.WriteLine($"  📝 Bad Request - Check request parameters");
                    break;
                    
                case 429:
                    Console.WriteLine($"  🚑 Rate limit exceeded");
                    var retryAfter = response.Headers?.FirstOrDefault(h => h.Name?.ToLower() == "retry-after")?.Value;
                    if (retryAfter != null && int.TryParse(retryAfter.ToString(), out int retrySeconds))
                    {
                        Console.WriteLine($"  🕰️ Server suggests retry after {retrySeconds} seconds");
                        if (retrySeconds <= 30) 
                        {
                            await Task.Delay(retrySeconds * 1000);
                        }
                    }
                    break;
                    
                case 500:
                case 502:
                case 503:
                case 504:
                    Console.WriteLine($"  🔧 Server error ({statusCode}) - Will retry");
                    break;
                    
                default:
                    Console.WriteLine($"  ❌ HTTP error {statusCode}: {response.ErrorMessage}");
                    break;
            }

            if (!string.IsNullOrEmpty(response.Content))
            {
                var preview = response.Content.Length > 200 ? response.Content.Substring(0, 200) + "..." : response.Content;
                Console.WriteLine($"  Error content: {preview}");
            }
        }

        private async Task<KlikResiResponse> ExecuteSingleApiRequestAsync(string origin, string destination, int weight, int attemptNumber)
        {
            var request = new RestRequest("api/rates", Method.Post);
            
            request.AddHeader("x-api-key", _apiKey);
            request.AddHeader("Content-Type", "application/json");
            request.AddHeader("User-Agent", "KlikResiOngkirCollector/1.0");

            // req body
            var requestData = new KlikResiRequest
            {
                Origin = origin,
                Destination = destination,
                Weight = weight
            };

            var json = JsonConvert.SerializeObject(requestData);
            request.AddJsonBody(json);

            if (attemptNumber == 1) //1 req
            {
                Console.WriteLine($"  📋 Request Details:");
                Console.WriteLine($"    URL: {_client.Options.BaseUrl}{request.Resource}");
                Console.WriteLine($"    Method: {request.Method}");
                Console.WriteLine($"    API Key: {_apiKey.Substring(0, Math.Min(8, _apiKey.Length))}***");
                Console.WriteLine($"    Body: {json}");
            }

            var response = await _client.ExecuteAsync(request);
            
            return await ProcessApiResponseAsync(response, attemptNumber);
        }

        private async Task<KlikResiResponse> ProcessApiResponseAsync(RestResponse response, int attemptNumber)
        {
            Console.WriteLine($"  📈 Response: {response.StatusCode} ({(int)response.StatusCode})");
            
            if (response.IsSuccessful)
            {
                return await HandleSuccessResponseAsync(response);
            }
            else
            {
                return await HandleErrorResponseAsync(response, attemptNumber);
            }
        }

        private Task<KlikResiResponse> HandleSuccessResponseAsync(RestResponse response)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(response.Content))
                {
                    Console.WriteLine($"  ⚠️ Empty response content");
                    return Task.FromResult<KlikResiResponse>(null);
                }

                var trimmedContent = response.Content.TrimStart();
                if (!trimmedContent.StartsWith("{") && !trimmedContent.StartsWith("["))
                {
                    Console.WriteLine($"  ⚠️ Response is not JSON format");
                    Console.WriteLine($"  Content preview: {response.Content.Substring(0, Math.Min(200, response.Content.Length))}...");
                    return Task.FromResult<KlikResiResponse>(null);
                }

                var result = JsonConvert.DeserializeObject<KlikResiResponse>(response.Content);
                
                if (result?.Data?.Pricing != null && result.Data.Pricing.Count > 0)
                {
                    Console.WriteLine($"  ✅ Successfully parsed {result.Data.Pricing.Count} pricing options");
                    return Task.FromResult(result);
                }
                else
                {
                    Console.WriteLine($"  ⚠️ Valid JSON but no pricing data found");
                    return Task.FromResult<KlikResiResponse>(null);
                }
            }
            catch (JsonException jsonEx)
            {
                Console.WriteLine($"  ❌ JSON parsing error: {jsonEx.Message}");
                Console.WriteLine($"  Response content: {response.Content?.Substring(0, Math.Min(300, response.Content?.Length ?? 0))}...");
                return Task.FromResult<KlikResiResponse>(null);
            }
        }

        private async Task<KlikResiResponse> HandleErrorResponseAsync(RestResponse response, int attemptNumber)
        {
            var statusCode = (int)response.StatusCode;
            
            switch (statusCode)
            {
                case 401: 
                    Console.WriteLine($"  🔒 Authentication failed - Invalid API key");
                    if (!string.IsNullOrEmpty(response.Content) && response.Content.Contains("invalid"))
                    {
                        Console.WriteLine($"  ❌ API key is definitively invalid. Stopping retries.");
                        return null; 
                    }
                    break;
                    
                case 429:
                    Console.WriteLine($"  🚑 Rate limit exceeded");
                    var retryAfter = response.Headers?.FirstOrDefault(h => h.Name?.ToLower() == "retry-after")?.Value;
                    if (retryAfter != null && int.TryParse(retryAfter.ToString(), out int retrySeconds))
                    {
                        Console.WriteLine($"  🕰️ Server suggests retry after {retrySeconds} seconds");
                        if (retrySeconds <= 30) 
                        {
                            await Task.Delay(retrySeconds * 1000);
                        }
                    }
                    break;
                    
                case 500:
                case 502:
                case 503:
                case 504:
                    Console.WriteLine($"  🔧 Server error ({statusCode}) - Will retry");
                    break;
                    
                default:
                    Console.WriteLine($"  ❌ HTTP error {statusCode}: {response.ErrorMessage}");
                    break;
            }

            if (!string.IsNullOrEmpty(response.Content))
            {
                var preview = response.Content.Length > 200 ? response.Content.Substring(0, 200) + "..." : response.Content;
                Console.WriteLine($"  Error content: {preview}");
            }
            
            return null;
        }

        //public async Task<bool> TestApiConnectionAsync()
        //{
        //    try
        //    {
        //        var testResult = await GetRatesAsync(
        //            "Secang, Kabupaten Magelang, Jawa Tengah",
        //            "Depok, Kabupaten Cirebon, Jawa Barat",
        //            1
        //        );

        //        return testResult != null && testResult.Data != null;
        //    }
        //    catch (Exception ex)
        //    {
        //        Console.WriteLine($"API connection test failed: {ex.Message}");
        //        return false;
        //    }
        //}

        public void Dispose()
        {
            _client?.Dispose();
        }
    }
}
