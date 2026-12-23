using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TimetableApp.Data;
using TimetableApp.Models;

namespace TimetableApp.Services
{
    public class AiQuotaStatus
    {
        public int DailyLimit { get; set; } // 0 = Không giới hạn (Admin)
        public int UsedToday { get; set; }
        public bool IsUnlimited => DailyLimit <= 0;
        public int Remaining => IsUnlimited ? int.MaxValue : Math.Max(0, DailyLimit - UsedToday);
        public bool IsExhausted => !IsUnlimited && UsedToday >= DailyLimit;
    }

    public class AiUsageGuardService
    {
        private readonly IMemoryCache _cache;
        private readonly IDbContextFactory<TimetableContext> _dbFactory;
        private readonly IConfiguration _config;

        private static readonly SemaphoreSlim _quotaLock = new(1, 1);
        private static long _cacheHits;
        private static long _cacheStores;
        private static long _cacheGeneration = 1;

        public AiUsageGuardService(
            IMemoryCache cache,
            IDbContextFactory<TimetableContext> dbFactory,
            IConfiguration config)
        {
            _cache = cache;
            _dbFactory = dbFactory;
            _config = config;
        }

        public long TotalCacheHits => Interlocked.Read(ref _cacheHits);
        public long TotalCacheEntries => Interlocked.Read(ref _cacheStores);

        // Tăng thế hệ Cache khi Admin đổi/lưu mới Gemini API Key để vô hiệu hóa toàn bộ bản cache cũ lập tức
        public void InvalidateCacheGeneration()
        {
            Interlocked.Increment(ref _cacheGeneration);
        }

        // Tính khóa Cache SHA-256 từ toàn bộ byte file + nội dung chữ + ngữ cảnh (đảm bảo 50 người gửi cùng 1 ảnh chỉ gọi AI 1 lần!)
        public (string CacheKey, string ShortHash) ComputeSha256Key(
            string scope,
            byte[]? fileBytes,
            string? textContent,
            string? contextSignature = null)
        {
            using var sha = SHA256.Create();
            using var ms = new MemoryStream();

            void WriteStr(string? s)
            {
                var bytes = Encoding.UTF8.GetBytes(s ?? string.Empty);
                ms.Write(bytes, 0, bytes.Length);
                ms.WriteByte(0x1F); // Separator
            }

            WriteStr(scope.ToLowerInvariant());
            WriteStr(contextSignature);
            WriteStr((textContent ?? string.Empty).Trim());
            if (fileBytes != null && fileBytes.Length > 0)
            {
                ms.Write(fileBytes, 0, fileBytes.Length);
            }

            var hashBytes = sha.ComputeHash(ms.ToArray());
            var hex = Convert.ToHexString(hashBytes).ToLowerInvariant();
            var gen = Interlocked.Read(ref _cacheGeneration);
            return ($"ai_sha256:g{gen}:{scope}:{hex}", hex.Substring(0, 12));
        }

        // Lưu & đọc dưới dạng JSON bất biến để nhiều người dùng đồng thời không ghi đè dữ liệu lẫn nhau
        public bool TryGetCached<T>(string cacheKey, out T? result) where T : class
        {
            result = null;
            if (_cache.TryGetValue(cacheKey, out string? cachedJson) && !string.IsNullOrWhiteSpace(cachedJson))
            {
                try
                {
                    result = JsonSerializer.Deserialize<T>(cachedJson);
                    if (result != null)
                    {
                        Interlocked.Increment(ref _cacheHits);
                        return true;
                    }
                }
                catch
                {
                    // Bỏ qua cache lỗi
                }
            }
            return false;
        }

        public void StoreCached<T>(string cacheKey, T value) where T : class
        {
            try
            {
                int cacheHours = _config.GetValue<int?>("AiSettings:CacheHours") ?? 24;
                if (cacheHours <= 0) cacheHours = 24;

                var json = JsonSerializer.Serialize(value);
                var opts = new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(cacheHours),
                    SlidingExpiration = TimeSpan.FromHours(Math.Min(6, cacheHours))
                };

                bool existed = _cache.TryGetValue(cacheKey, out _);
                _cache.Set(cacheKey, json, opts);
                if (!existed) Interlocked.Increment(ref _cacheStores);
            }
            catch
            {
                // Bỏ qua lỗi cache
            }
        }

        public int GetDailyLimit(string? role)
        {
            if (string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase))
                return _config.GetValue<int?>("AiSettings:DailyLimits:Admin") ?? 0;
            if (string.Equals(role, "Teacher", StringComparison.OrdinalIgnoreCase))
                return _config.GetValue<int?>("AiSettings:DailyLimits:Teacher") ?? 20;
            return _config.GetValue<int?>("AiSettings:DailyLimits:Student") ?? 5;
        }

        public async Task<AiQuotaStatus> GetQuotaStatusAsync(int userId, string? role)
        {
            int limit = GetDailyLimit(role);
            int used = 0;

            if (userId > 0)
            {
                var todayKey = DateTime.Today.ToString("yyyy-MM-dd");
                await using var db = await _dbFactory.CreateDbContextAsync();
                used = await db.AiDailyUsages
                    .Where(a => a.UserId == userId && a.UsageDate == todayKey)
                    .Select(a => a.UsedCount)
                    .FirstOrDefaultAsync();
            }

            return new AiQuotaStatus
            {
                DailyLimit = limit,
                UsedToday = used
            };
        }

        // Kiểm tra & trừ 1 lượt AI/ngày nguyên tử (chỉ gọi khi Cache Miss và chuẩn bị gọi Gemini Cloud)
        public async Task<(bool Allowed, AiQuotaStatus Status)> TryReserveDailyQuotaAsync(int userId, string? role)
        {
            int limit = GetDailyLimit(role);
            if (userId <= 0)
            {
                return (true, new AiQuotaStatus { DailyLimit = limit, UsedToday = 0 });
            }

            await _quotaLock.WaitAsync();
            try
            {
                var todayKey = DateTime.Today.ToString("yyyy-MM-dd");
                await using var db = await _dbFactory.CreateDbContextAsync();
                var record = await db.AiDailyUsages
                    .FirstOrDefaultAsync(a => a.UserId == userId && a.UsageDate == todayKey);

                int currentUsed = record?.UsedCount ?? 0;
                if (limit > 0 && currentUsed >= limit)
                {
                    return (false, new AiQuotaStatus { DailyLimit = limit, UsedToday = currentUsed });
                }

                if (record == null)
                {
                    record = new AiDailyUsage
                    {
                        UserId = userId,
                        UsageDate = todayKey,
                        UsedCount = 1,
                        UpdatedAt = DateTime.Now
                    };
                    db.AiDailyUsages.Add(record);
                }
                else
                {
                    record.UsedCount++;
                    record.UpdatedAt = DateTime.Now;
                }

                await db.SaveChangesAsync();
                return (true, new AiQuotaStatus { DailyLimit = limit, UsedToday = record.UsedCount });
            }
            finally
            {
                _quotaLock.Release();
            }
        }

        // Hoàn lại 1 lượt nếu gọi Gemini Cloud bị lỗi mạng/503 hoặc hạ cấp sang bộ đọc nội bộ (0 token)
        public async Task RefundDailyQuotaAsync(int userId)
        {
            if (userId <= 0) return;
            await _quotaLock.WaitAsync();
            try
            {
                var todayKey = DateTime.Today.ToString("yyyy-MM-dd");
                await using var db = await _dbFactory.CreateDbContextAsync();
                var record = await db.AiDailyUsages
                    .FirstOrDefaultAsync(a => a.UserId == userId && a.UsageDate == todayKey);

                if (record != null && record.UsedCount > 0)
                {
                    record.UsedCount--;
                    record.UpdatedAt = DateTime.Now;
                    await db.SaveChangesAsync();
                }
            }
            finally
            {
                _quotaLock.Release();
            }
        }

        public async Task<(int TodayTotalCalls, long TotalCacheHits)> GetAdminStatsAsync()
        {
            var todayKey = DateTime.Today.ToString("yyyy-MM-dd");
            await using var db = await _dbFactory.CreateDbContextAsync();
            int todayCalls = await db.AiDailyUsages
                .Where(a => a.UsageDate == todayKey)
                .SumAsync(a => (int?)a.UsedCount) ?? 0;
            return (todayCalls, TotalCacheHits);
        }
    }
}
