using Newtonsoft.Json;

namespace KLIKRESIONGKIR.Models
{
    public class KlikResiResponse
    {
        [JsonProperty("data")]
        public KlikResiData? Data { get; set; }
    }

    public class KlikResiData
    {
        [JsonProperty("origin")]
        public LocationInfo? Origin { get; set; }

        [JsonProperty("destination")]
        public LocationInfo? Destination { get; set; }

        [JsonProperty("pricing")]
        public List<PricingInfo>? Pricing { get; set; }
    }

    public class LocationInfo
    {
        [JsonProperty("id")]
        public string? Id { get; set; }

        [JsonProperty("name")]
        public string? Name { get; set; }
    }

    public class PricingInfo
    {
        [JsonProperty("type")]
        public string? Type { get; set; }

        [JsonProperty("courier_code")]
        public string? CourierCode { get; set; }

        [JsonProperty("courier_name")]
        public string? CourierName { get; set; }

        [JsonProperty("service")]
        public string? Service { get; set; }

        [JsonProperty("price")]
        public int Price { get; set; }

        [JsonProperty("duration")]
        public string? Duration { get; set; }
    }

    public class KlikResiRequest
    {
        [JsonProperty("origin")]
        public string? Origin { get; set; }

        [JsonProperty("destination")]
        public string? Destination { get; set; }

        [JsonProperty("weight")]
        public int Weight { get; set; }
    }
}
