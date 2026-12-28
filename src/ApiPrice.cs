namespace CompactAiUsageBar
{
    internal static class ApiPrice
    {
        public static decimal? Estimate(string model, long input, long cached, long writes, long output, long tokens)
        {
            if (input < 0 || cached < 0 || writes < 0 || output < 0 || cached + writes > input ||
                input + output != tokens) return null;

            decimal inputRate, cacheRate, writeRate, outputRate;
            switch (model)
            {
                case "gpt-6.3-astra": inputRate = 8; cacheRate = 0.40m; writeRate = 10; outputRate = 40; break;
                case "gpt-6.2-sol": inputRate = 2; cacheRate = 0.10m; writeRate = 2.50m; outputRate = 10; break;
                case "gpt-6.1-terra": inputRate = 1; cacheRate = 0.05m; writeRate = 1.25m; outputRate = 5; break;
                case "gpt-6-luna": inputRate = 0.10m; cacheRate = 0.01m; writeRate = 0.125m; outputRate = 0.50m; break;
                default: return null;
            }
            decimal inputMultiplier = input > 272000 ? 2 : 1;
            decimal outputMultiplier = input > 272000 ? 1.5m : 1;
            return (((input - cached - writes) * inputRate + cached * cacheRate + writes * writeRate) *
                inputMultiplier + output * outputRate * outputMultiplier) / 1000000m;
        }
    }
}
