using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;

namespace TimetableApp.Services
{
    public class RoomSlotCandidate
    {
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public int Capacity { get; set; }
        public string Building { get; set; } = string.Empty;
        public int DayOfWeek { get; set; }
        public string SessionKey { get; set; } = "Morning"; // Morning | Afternoon | Evening
        public int StartPeriod { get; set; }
        public int EndPeriod { get; set; }

        // Thông tin ghép khe tiết (Gap Packing)
        public bool IsGapFill { get; set; }
        public bool IsPerfectFit { get; set; }
        public int ResidualGapAfter { get; set; }
        public int SessionUtilizationPercent { get; set; }
        public string ExistingNeighborSummary { get; set; } = string.Empty;
        public string PackingBadge { get; set; } = string.Empty;
        public int Score { get; set; }
    }

    public class RoomGapInfo
    {
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string Building { get; set; } = string.Empty;
        public int DayOfWeek { get; set; }
        public string SessionKey { get; set; } = "Morning";
        public int GapStart { get; set; }
        public int GapEnd { get; set; }
        public int GapLength => GapEnd - GapStart + 1;
        public string OccupiedSummary { get; set; } = string.Empty;
    }

    public class BatchDemandItem
    {
        public string TempId { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string ClassName { get; set; } = string.Empty;
        public int SubjectId { get; set; }
        public string SubjectName { get; set; } = string.Empty;
        public int TeacherId { get; set; }
        public string TeacherName { get; set; } = string.Empty;
        public int DurationPeriods { get; set; } = 3; // 1..5
        public int PreferredDay { get; set; } = 0; // 0 = bất kỳ (Thứ 2..7)
        public string PreferredSession { get; set; } = "Morning"; // Morning | Afternoon | Evening | Any
    }

    public class BatchAllocationResult
    {
        public List<BatchAllocatedSlot> Allocations { get; set; } = new();
        public List<BatchDemandItem> Unscheduled { get; set; } = new();
        public int MaxRoomsAllowed { get; set; }
        public int RoomsActuallyUsed { get; set; }
        public int NaiveRoomsNeeded { get; set; }
        public int PerfectGapPacksCount { get; set; }
        public int TotalGapPacksCount { get; set; }
        public double AverageRoomSessionFillPercent { get; set; }
        public int RoomsSaved => Math.Max(0, NaiveRoomsNeeded - RoomsActuallyUsed);
    }

    public class BatchAllocatedSlot
    {
        public BatchDemandItem Demand { get; set; } = new();
        public int RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public int DayOfWeek { get; set; }
        public string SessionKey { get; set; } = "Morning";
        public int StartPeriod { get; set; }
        public int EndPeriod { get; set; }
        public bool IsGapFill { get; set; }
        public bool IsPerfectFit { get; set; }
        public string PackingNote { get; set; } = string.Empty;
    }

    public class SmartRoomSchedulerService
    {
        private readonly IDbContextFactory<TimetableContext> _dbFactory;

        private static readonly (string Key, int MinP, int MaxP)[] Sessions =
        {
            ("Morning", 1, 5),
            ("Afternoon", 6, 10),
            ("Evening", 11, 13)
        };

        public SmartRoomSchedulerService(IDbContextFactory<TimetableContext> dbFactory)
        {
            _dbFactory = dbFactory;
        }

        private static string ExtractBuilding(string? roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return "Khác";
            var clean = roomName.Trim().ToUpperInvariant();
            var dot = clean.IndexOf('.');
            if (dot > 0 && dot <= 4) return clean.Substring(0, dot);
            if (clean.Length >= 2 && char.IsLetter(clean[0]) && char.IsDigit(clean[1])) return clean.Substring(0, 2);
            return "Khác";
        }

        private static bool DatesOverlap(DateTime? sA, DateTime? eA, DateTime? sB, DateTime? eB)
        {
            var a1 = sA?.Date ?? DateTime.MinValue;
            var a2 = eA?.Date ?? DateTime.MaxValue;
            var b1 = sB?.Date ?? DateTime.MinValue;
            var b2 = eB?.Date ?? DateTime.MaxValue;
            return a1 <= b2 && b1 <= a2;
        }

        private static List<(int Start, int End)> FindContiguousFreeGaps(bool[] busyPeriods, int minP, int maxP)
        {
            var gaps = new List<(int Start, int End)>();
            int curStart = -1;
            for (int p = minP; p <= maxP; p++)
            {
                if (!busyPeriods[p])
                {
                    if (curStart == -1) curStart = p;
                }
                else
                {
                    if (curStart != -1)
                    {
                        gaps.Add((curStart, p - 1));
                        curStart = -1;
                    }
                }
            }
            if (curStart != -1) gaps.Add((curStart, maxP));
            return gaps;
        }

        // =================== 1. TÌM VỊ TRÍ GHÉP KHE TRỐNG TỐI ƯU CHO 1 BUỔI HỌC (BEST-FIT) ===================
        public async Task<List<RoomSlotCandidate>> FindBestFitSlotsAsync(
            string className,
            int teacherId,
            int durationPeriods,
            int dayFilter = 0,          // 0 = Thứ 2..7
            string sessionFilter = "Any",
            string buildingFilter = "All",
            DateTime? startDate = null,
            DateTime? endDate = null,
            int maxResults = 15)
        {
            durationPeriods = Math.Clamp(durationPeriods, 1, 5);
            var targetClasses = (className ?? string.Empty)
                .Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .ToList();

            await using var db = await _dbFactory.CreateDbContextAsync();

            var rooms = await db.Rooms.OrderBy(r => r.RoomName).ToListAsync();
            if (!string.IsNullOrWhiteSpace(buildingFilter) && !buildingFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                rooms = rooms.Where(r => string.Equals(ExtractBuilding(r.RoomName), buildingFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var allSchedules = await db.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Room)
                .ToListAsync();

            var activeSchedules = allSchedules
                .Where(s => DatesOverlap(s.StartDate, s.EndDate, startDate, endDate))
                .ToList();

            var days = dayFilter is >= 2 and <= 8
                ? new[] { dayFilter }
                : new[] { 2, 3, 4, 5, 6, 7 };

            var targetSessions = Sessions
                .Where(s => sessionFilter.Equals("Any", StringComparison.OrdinalIgnoreCase) ||
                            s.Key.Equals(sessionFilter, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var results = new List<RoomSlotCandidate>();

            foreach (var day in days)
            {
                var dayScheds = activeSchedules.Where(s => s.DayOfWeek == day).ToList();

                // Đánh dấu tiết bận của Lớp & Giảng viên trong ngày này
                var classBusy = new bool[16];
                var teacherBusy = new bool[16];

                foreach (var sc in dayScheds)
                {
                    if (teacherId > 0 && sc.TeacherId == teacherId)
                    {
                        for (int p = sc.StartPeriod; p <= Math.Min(15, sc.EndPeriod); p++) teacherBusy[p] = true;
                    }
                    if (targetClasses.Any() && sc.GetClassList().Any(ec => targetClasses.Any(tc => string.Equals(ec, tc, StringComparison.OrdinalIgnoreCase))))
                    {
                        for (int p = sc.StartPeriod; p <= Math.Min(15, sc.EndPeriod); p++) classBusy[p] = true;
                    }
                }

                foreach (var (sesKey, minP, maxP) in targetSessions)
                {
                    int sesLen = maxP - minP + 1;
                    if (durationPeriods > sesLen) continue;

                    foreach (var room in rooms)
                    {
                        var roomSesScheds = dayScheds
                            .Where(s => s.RoomId == room.RoomId && s.StartPeriod <= maxP && s.EndPeriod >= minP)
                            .OrderBy(s => s.StartPeriod)
                            .ToList();

                        var roomBusy = new bool[16];
                        int alreadyUsedInSes = 0;
                        foreach (var rs in roomSesScheds)
                        {
                            for (int p = Math.Max(minP, rs.StartPeriod); p <= Math.Min(maxP, rs.EndPeriod); p++)
                            {
                                if (!roomBusy[p])
                                {
                                    roomBusy[p] = true;
                                    alreadyUsedInSes++;
                                }
                            }
                        }

                        var gaps = FindContiguousFreeGaps(roomBusy, minP, maxP);
                        if (!gaps.Any()) continue;

                        bool hasExistingNeighbor = alreadyUsedInSes > 0;

                        // Chọn khe trống khít nhất (Best-Fit) trong phòng & buổi này mà Lớp + GV đều rảnh
                        RoomSlotCandidate? bestForRoomSes = null;

                        foreach (var (gStart, gEnd) in gaps)
                        {
                            int gLen = gEnd - gStart + 1;
                            if (gLen < durationPeriods) continue;

                            // Thử đặt sát đầu khe (hoặc sát cuối khe nếu sát lớp đang học phía sau)
                            var candidateStarts = new List<int> { gStart };
                            if (gEnd - durationPeriods + 1 != gStart)
                            {
                                candidateStarts.Add(gEnd - durationPeriods + 1);
                            }

                            foreach (var stP in candidateStarts)
                            {
                                int enP = stP + durationPeriods - 1;
                                bool conflictCT = false;
                                for (int p = stP; p <= enP; p++)
                                {
                                    if (classBusy[p] || teacherBusy[p])
                                    {
                                        conflictCT = true;
                                        break;
                                    }
                                }
                                if (conflictCT) continue;

                                int residual = gLen - durationPeriods;
                                bool isPerfectFit = hasExistingNeighbor && residual == 0;
                                int newUsed = alreadyUsedInSes + durationPeriods;
                                int utilPct = (int)Math.Round(100.0 * newUsed / sesLen);

                                // Công thức điểm Best-Fit Bin-Packing:
                                // 1. Ghép khít 100% vào phòng đang có lớp (dư 0 tiết) -> +1000 điểm!
                                // 2. Ghép vào khe trống của phòng đang dùng (dư ít nhất) -> +700 - residual*40
                                // 3. Mở phòng trống hoàn toàn -> +300 - residual*20 (ưu tiên phòng sức chứa vừa phải)
                                int score;
                                string badge;
                                if (isPerfectFit)
                                {
                                    score = 1000 + utilPct * 2;
                                    badge = "🎯 Ghép khít 100% khe trống";
                                }
                                else if (hasExistingNeighbor)
                                {
                                    score = 720 - residual * 45 + utilPct;
                                    badge = $"🧩 Ghép khe trống (còn dư {residual} tiết)";
                                }
                                else
                                {
                                    score = 300 - residual * 20 - Math.Min(room.Capacity, 100) / 10;
                                    badge = "🚪 Mở phòng trống mới";
                                }

                                var neighborTxt = hasExistingNeighbor
                                    ? string.Join("; ", roomSesScheds.Select(x => $"T{x.StartPeriod}→{x.EndPeriod}: {x.ClassName} ({x.Subject?.SubjectName})"))
                                    : "Phòng đang trống cả buổi";

                                var cand = new RoomSlotCandidate
                                {
                                    RoomId = room.RoomId,
                                    RoomName = room.RoomName,
                                    Capacity = room.Capacity,
                                    Building = ExtractBuilding(room.RoomName),
                                    DayOfWeek = day,
                                    SessionKey = sesKey,
                                    StartPeriod = stP,
                                    EndPeriod = enP,
                                    IsGapFill = hasExistingNeighbor,
                                    IsPerfectFit = isPerfectFit,
                                    ResidualGapAfter = residual,
                                    SessionUtilizationPercent = utilPct,
                                    ExistingNeighborSummary = neighborTxt,
                                    PackingBadge = badge,
                                    Score = score
                                };

                                if (bestForRoomSes == null || cand.Score > bestForRoomSes.Score)
                                {
                                    bestForRoomSes = cand;
                                }
                            }
                        }

                        if (bestForRoomSes != null)
                        {
                            results.Add(bestForRoomSes);
                        }
                    }
                }
            }

            return results
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.DayOfWeek)
                .ThenBy(r => r.StartPeriod)
                .ThenBy(r => r.RoomName)
                .Take(maxResults)
                .ToList();
        }

        // =================== 2. QUÉT TOÀN BỘ KHE TIẾT TRỐNG HIỆN CÓ TRONG TUẦN ===================
        public async Task<List<RoomGapInfo>> ScanExistingRoomGapsAsync(DateTime weekDate, int minGapPeriods = 1, string buildingFilter = "All")
        {
            int diffFromMon = ((int)weekDate.DayOfWeek + 6) % 7;
            DateTime weekStart = weekDate.Date.AddDays(-diffFromMon);

            await using var db = await _dbFactory.CreateDbContextAsync();
            var rooms = await db.Rooms.OrderBy(r => r.RoomName).ToListAsync();
            if (!string.IsNullOrWhiteSpace(buildingFilter) && !buildingFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                rooms = rooms.Where(r => string.Equals(ExtractBuilding(r.RoomName), buildingFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var schedules = await db.Schedules
                .Include(s => s.Subject)
                .ToListAsync();

            var gapsList = new List<RoomGapInfo>();

            for (int day = 2; day <= 7; day++)
            {
                var curDate = weekStart.AddDays(day - 2);
                var dayScheds = schedules.Where(s =>
                    s.DayOfWeek == day &&
                    (!s.StartDate.HasValue || curDate >= s.StartDate.Value.Date) &&
                    (!s.EndDate.HasValue || curDate <= s.EndDate.Value.Date)).ToList();

                foreach (var room in rooms)
                {
                    foreach (var (sesKey, minP, maxP) in Sessions)
                    {
                        var roomSes = dayScheds
                            .Where(s => s.RoomId == room.RoomId && s.StartPeriod <= maxP && s.EndPeriod >= minP)
                            .OrderBy(s => s.StartPeriod)
                            .ToList();

                        // Chỉ liệt kê phòng ĐÃ CÓ LỚP HỌC trong buổi nhưng vẫn còn khe trống (chưa kín 100%)
                        if (!roomSes.Any()) continue;

                        var busy = new bool[16];
                        foreach (var rs in roomSes)
                        {
                            for (int p = Math.Max(minP, rs.StartPeriod); p <= Math.Min(maxP, rs.EndPeriod); p++) busy[p] = true;
                        }

                        var gaps = FindContiguousFreeGaps(busy, minP, maxP);
                        var occText = string.Join("; ", roomSes.Select(x => $"T{x.StartPeriod}→{x.EndPeriod}: {x.ClassName} ({x.Subject?.SubjectName})"));

                        foreach (var (gs, ge) in gaps)
                        {
                            if (ge - gs + 1 >= minGapPeriods)
                            {
                                gapsList.Add(new RoomGapInfo
                                {
                                    RoomId = room.RoomId,
                                    RoomName = room.RoomName,
                                    Building = ExtractBuilding(room.RoomName),
                                    DayOfWeek = day,
                                    SessionKey = sesKey,
                                    GapStart = gs,
                                    GapEnd = ge,
                                    OccupiedSummary = occText
                                });
                            }
                        }
                    }
                }
            }

            return gapsList
                .OrderByDescending(g => g.GapLength)
                .ThenBy(g => g.DayOfWeek)
                .ThenBy(g => g.RoomName)
                .ToList();
        }

        // =================== 3. THUẬT TOÁN XẾP HÀNG LOẠT BEST-FIT DECREASING (SỐ PHÒNG < SỐ LỚP) ===================
        public async Task<BatchAllocationResult> SolveRoomConstrainedBatchAsync(
            List<BatchDemandItem> demands,
            int maxRoomsToUse,
            string buildingFilter = "All",
            bool includeExistingDbSchedules = false,
            DateTime? startDate = null,
            DateTime? endDate = null)
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            var rooms = await db.Rooms.OrderBy(r => r.RoomName).ToListAsync();
            if (!string.IsNullOrWhiteSpace(buildingFilter) && !buildingFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                rooms = rooms.Where(r => string.Equals(ExtractBuilding(r.RoomName), buildingFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            }

            maxRoomsToUse = Math.Clamp(maxRoomsToUse, 1, Math.Max(1, rooms.Count));
            var poolRooms = rooms.Take(maxRoomsToUse).ToList();
            var poolRoomIds = poolRooms.Select(r => r.RoomId).ToHashSet();

            // Trạng thái chiếm dụng trong bộ nhớ: (RoomId, Day) -> bool[16] & mô tả lớp đã xếp
            var roomBusyMap = new Dictionary<(int RoomId, int Day), bool[]>();
            var roomSessionLabels = new Dictionary<(int RoomId, int Day, string SesKey), List<string>>();
            var classBusyMap = new Dictionary<(string Cls, int Day), bool[]>();
            var teacherBusyMap = new Dictionary<(int Tid, int Day), bool[]>();

            bool[] GetRoomBusy(int rid, int d)
            {
                if (!roomBusyMap.TryGetValue((rid, d), out var arr)) { arr = new bool[16]; roomBusyMap[(rid, d)] = arr; }
                return arr;
            }
            bool[] GetClassBusy(string cls, int d)
            {
                var key = (cls.Trim().ToUpperInvariant(), d);
                if (!classBusyMap.TryGetValue(key, out var arr)) { arr = new bool[16]; classBusyMap[key] = arr; }
                return arr;
            }
            bool[] GetTeacherBusy(int tid, int d)
            {
                if (!teacherBusyMap.TryGetValue((tid, d), out var arr)) { arr = new bool[16]; teacherBusyMap[(tid, d)] = arr; }
                return arr;
            }

            if (includeExistingDbSchedules)
            {
                var dbScheds = (await db.Schedules.ToListAsync())
                    .Where(s => DatesOverlap(s.StartDate, s.EndDate, startDate, endDate))
                    .ToList();

                foreach (var sc in dbScheds)
                {
                    if (poolRoomIds.Contains(sc.RoomId))
                    {
                        var rb = GetRoomBusy(sc.RoomId, sc.DayOfWeek);
                        for (int p = sc.StartPeriod; p <= Math.Min(15, sc.EndPeriod); p++) rb[p] = true;
                    }
                    var tb = GetTeacherBusy(sc.TeacherId, sc.DayOfWeek);
                    for (int p = sc.StartPeriod; p <= Math.Min(15, sc.EndPeriod); p++) tb[p] = true;
                    foreach (var cls in sc.GetClassList())
                    {
                        var cb = GetClassBusy(cls, sc.DayOfWeek);
                        for (int p = sc.StartPeriod; p <= Math.Min(15, sc.EndPeriod); p++) cb[p] = true;
                    }
                }
            }

            // BEST-FIT DECREASING: Sắp xếp các buổi học dài trước (5 -> 4 -> 3 -> 2 -> 1 tiết)
            // Buổi dài 3 tiết mở phòng trước, buổi 2 tiết tự động chui khít vào T4->5 (hoặc T9->10)!
            var sortedDemands = demands
                .OrderByDescending(d => d.DurationPeriods)
                .ThenBy(d => d.PreferredDay == 0 ? 99 : d.PreferredDay)
                .ThenBy(d => d.ClassName)
                .ToList();

            var result = new BatchAllocationResult
            {
                MaxRoomsAllowed = maxRoomsToUse,
                NaiveRoomsNeeded = demands.Count // Nếu mỗi lớp/buổi chiếm riêng 1 phòng-buổi không ghép khe
            };

            var usedRoomIds = new HashSet<int>();
            var usedRoomDaySessions = new HashSet<(int RoomId, int Day, string SesKey)>();

            foreach (var item in sortedDemands)
            {
                int dur = Math.Clamp(item.DurationPeriods, 1, 5);
                var days = item.PreferredDay is >= 2 and <= 7 ? new[] { item.PreferredDay } : new[] { 2, 3, 4, 5, 6, 7 };
                var sesList = Sessions
                    .Where(s => item.PreferredSession.Equals("Any", StringComparison.OrdinalIgnoreCase) ||
                                s.Key.Equals(item.PreferredSession, StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                BatchAllocatedSlot? bestChoice = null;
                int bestScore = int.MinValue;

                foreach (var day in days)
                {
                    var cb = GetClassBusy(item.ClassName, day);
                    var tb = item.TeacherId > 0 ? GetTeacherBusy(item.TeacherId, day) : null;

                    foreach (var (sesKey, minP, maxP) in sesList)
                    {
                        int sesLen = maxP - minP + 1;
                        if (dur > sesLen) continue;

                        foreach (var room in poolRooms)
                        {
                            var rb = GetRoomBusy(room.RoomId, day);
                            int alreadyUsed = 0;
                            for (int p = minP; p <= maxP; p++)
                            {
                                if (rb[p]) alreadyUsed++;
                            }

                            var gaps = FindContiguousFreeGaps(rb, minP, maxP);
                            foreach (var (gs, ge) in gaps)
                            {
                                int gLen = ge - gs + 1;
                                if (gLen < dur) continue;

                                int stP = gs;
                                int enP = gs + dur - 1;
                                bool clash = false;
                                for (int p = stP; p <= enP; p++)
                                {
                                    if (cb[p] || (tb != null && tb[p])) { clash = true; break; }
                                }
                                if (clash) continue;

                                int residual = gLen - dur;
                                bool isGapFill = alreadyUsed > 0;
                                bool isPerfect = isGapFill && residual == 0;

                                // Ưu tiên tối đa: (1) Ghép khít 100% khe trống -> (2) Ghép vào phòng đang mở trong buổi -> (3) Tái sử dụng phòng đã mở ở buổi khác -> (4) Mở phòng hoàn toàn mới
                                int score;
                                string note;
                                if (isPerfect)
                                {
                                    score = 10000 - day * 5;
                                    var prev = roomSessionLabels.TryGetValue((room.RoomId, day, sesKey), out var lbls) ? string.Join(", ", lbls) : "";
                                    note = $"🎯 Ghép khít 100% sau [{prev}] → Kín {sesLen}/{sesLen} tiết";
                                }
                                else if (isGapFill)
                                {
                                    score = 7000 - residual * 100 - day * 5;
                                    var prev = roomSessionLabels.TryGetValue((room.RoomId, day, sesKey), out var lbls) ? string.Join(", ", lbls) : "";
                                    note = $"🧩 Ghép khe trống sau [{prev}] (dư {residual} tiết)";
                                }
                                else if (usedRoomIds.Contains(room.RoomId))
                                {
                                    score = 4000 - residual * 30 - day * 5;
                                    note = "♻️ Tái sử dụng phòng trong nhóm giới hạn";
                                }
                                else
                                {
                                    score = 2000 - residual * 30 - day * 5;
                                    note = "🚪 Mở phòng mới";
                                }

                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    bestChoice = new BatchAllocatedSlot
                                    {
                                        Demand = item,
                                        RoomId = room.RoomId,
                                        RoomName = room.RoomName,
                                        DayOfWeek = day,
                                        SessionKey = sesKey,
                                        StartPeriod = stP,
                                        EndPeriod = enP,
                                        IsGapFill = isGapFill,
                                        IsPerfectFit = isPerfect,
                                        PackingNote = note
                                    };
                                }
                            }
                        }
                    }
                }

                if (bestChoice == null)
                {
                    result.Unscheduled.Add(item);
                    continue;
                }

                // Đánh dấu đã chiếm dụng
                var chosenRb = GetRoomBusy(bestChoice.RoomId, bestChoice.DayOfWeek);
                var chosenCb = GetClassBusy(item.ClassName, bestChoice.DayOfWeek);
                var chosenTb = item.TeacherId > 0 ? GetTeacherBusy(item.TeacherId, bestChoice.DayOfWeek) : null;
                for (int p = bestChoice.StartPeriod; p <= bestChoice.EndPeriod; p++)
                {
                    chosenRb[p] = true;
                    chosenCb[p] = true;
                    if (chosenTb != null) chosenTb[p] = true;
                }

                var labelKey = (bestChoice.RoomId, bestChoice.DayOfWeek, bestChoice.SessionKey);
                if (!roomSessionLabels.TryGetValue(labelKey, out var listLbl))
                {
                    listLbl = new List<string>();
                    roomSessionLabels[labelKey] = listLbl;
                }
                listLbl.Add($"{item.ClassName} T{bestChoice.StartPeriod}→{bestChoice.EndPeriod}");

                usedRoomIds.Add(bestChoice.RoomId);
                usedRoomDaySessions.Add(labelKey);
                result.Allocations.Add(bestChoice);
                if (bestChoice.IsGapFill) result.TotalGapPacksCount++;
                if (bestChoice.IsPerfectFit) result.PerfectGapPacksCount++;
            }

            // Số phòng-buổi thực tế đã dùng (so với Naive = mỗi lớp 1 phòng-buổi riêng biệt!)
            result.RoomsActuallyUsed = usedRoomDaySessions.Count;

            if (usedRoomDaySessions.Any())
            {
                double sumPct = 0;
                foreach (var (rid, day, sesKey) in usedRoomDaySessions)
                {
                    var (_, minP, maxP) = Sessions.First(s => s.Key == sesKey);
                    var rb = GetRoomBusy(rid, day);
                    int filled = 0;
                    for (int p = minP; p <= maxP; p++) if (rb[p]) filled++;
                    sumPct += 100.0 * filled / (maxP - minP + 1);
                }
                result.AverageRoomSessionFillPercent = Math.Round(sumPct / usedRoomDaySessions.Count, 1);
            }

            return result;
        }
    }
}
