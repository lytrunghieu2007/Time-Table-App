namespace TimetableApp.Services
{
    public class TomorrowReminderBackgroundService : BackgroundService
    {
        private readonly TomorrowScheduleService _tomorrowService;

        public TomorrowReminderBackgroundService(TomorrowScheduleService tomorrowService)
        {
            _tomorrowService = tomorrowService;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Đợi 10 giây sau khi ứng dụng khởi động xong
            try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (TaskCanceledException) { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Tự động gửi thông báo nhắc lịch ngày mai cho toàn bộ SV & GV (mỗi ngày tối đa 1 lần/người)
                    await _tomorrowService.EnsureAllUsersTomorrowDigestAsync();
                }
                catch
                {
                    // Không làm ảnh hưởng web server nếu có lỗi tạm thời
                }

                try { await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken); }
                catch (TaskCanceledException) { break; }
            }
        }
    }
}
