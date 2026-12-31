using System;
using System.Linq;
using System.Windows.Threading;
using FloatNote.Models;

namespace FloatNote.Services
{
    /// <summary>
    /// 零轮询消耗的精准定时提醒调度器：仅按最近一个未触发提醒的准确时间差设置单次唤醒定时器；无提醒时 0 唤醒
    /// </summary>
    public class ReminderService : IDisposable
    {
        private readonly NoteManager _manager;
        private readonly DispatcherTimer _nextDueTimer;

        public event Action<NoteItem> ReminderDue;

        public ReminderService(NoteManager manager)
        {
            _manager = manager;
            _nextDueTimer = new DispatcherTimer();
            _nextDueTimer.Tick += NextDueTimer_Tick;
            Reschedule();
        }

        public void SetReminder(NoteItem note, DateTime localTargetTime)
        {
            if (note == null) return;
            note.ReminderAtIso = localTargetTime.ToUniversalTime().ToString("o");
            note.ReminderNotified = false;
            note.Touch();
            _manager.Save();
            _manager.NotifyContentUpdated();
            Reschedule();
        }

        public void ClearReminder(NoteItem note)
        {
            if (note == null) return;
            note.ReminderAtIso = null;
            note.ReminderNotified = false;
            note.Touch();
            _manager.Save();
            _manager.NotifyContentUpdated();
            Reschedule();
        }

        public void AcknowledgeReminder(NoteItem note)
        {
            if (note == null) return;
            note.ReminderNotified = true;
            _manager.Save();
            _manager.NotifyContentUpdated();
            Reschedule();
        }

        public void Reschedule()
        {
            _nextDueTimer.Stop();

            DateTime nowUtc = DateTime.UtcNow;
            NoteItem earliest = null;
            DateTime earliestUtc = DateTime.MaxValue;

            foreach (NoteItem n in _manager.Notes)
            {
                if (!n.HasActiveReminder)
                    continue;
                DateTime dueUtc = n.ReminderAtUtc;
                if (dueUtc < earliestUtc)
                {
                    earliestUtc = dueUtc;
                    earliest = n;
                }
            }

            if (earliest == null)
                return; // 没有任何待触发提醒，保持定时器完全关闭（0% CPU）

            TimeSpan wait = earliestUtc - nowUtc;
            if (wait.TotalMilliseconds <= 200)
            {
                wait = TimeSpan.FromMilliseconds(200);
            }
            else if (wait.TotalHours > 12)
            {
                // 避免超长跨天睡眠时钟漂移，最长每 12 小时复核一次
                wait = TimeSpan.FromHours(12);
            }

            _nextDueTimer.Interval = wait;
            _nextDueTimer.Start();
        }

        private void NextDueTimer_Tick(object sender, EventArgs e)
        {
            _nextDueTimer.Stop();
            DateTime nowUtc = DateTime.UtcNow.AddSeconds(1);

            var dueNotes = _manager.Notes
                .Where(n => n.HasActiveReminder && n.ReminderAtUtc <= nowUtc)
                .ToList();

            foreach (NoteItem due in dueNotes)
            {
                due.ReminderNotified = true;
                Action<NoteItem> handler = ReminderDue;
                if (handler != null)
                    handler(due);
            }

            if (dueNotes.Count > 0)
            {
                _manager.Save();
                _manager.NotifyContentUpdated();
            }

            Reschedule();
        }

        /// <summary>
        /// 解析用户快捷时间输入：支持 "16:30"、"1630"、"+25" / "25m"（25分钟后）、"2h"（2小时后）、"2026-12-31 16:30"
        /// </summary>
        public static bool TryParseUserReminderInput(string input, out DateTime targetLocalTime, out string errorMsg)
        {
            targetLocalTime = DateTime.MinValue;
            errorMsg = null;

            if (string.IsNullOrWhiteSpace(input))
            {
                errorMsg = "请输入提醒时间";
                return false;
            }

            string s = input.Trim().Replace("：", ":");
            DateTime now = DateTime.Now;

            // 1. "+30" / "30m" / "30分" / "2h"
            string lower = s.ToLowerInvariant();
            if (lower.StartsWith("+") || lower.EndsWith("m") || lower.EndsWith("min") || lower.EndsWith("分钟") || lower.EndsWith("分"))
            {
                string numPart = lower.TrimStart('+').Replace("min", "").Replace("m", "").Replace("分钟", "").Replace("分", "").Trim();
                double mins;
                if (double.TryParse(numPart, out mins) && mins > 0 && mins <= 43200)
                {
                    targetLocalTime = now.AddMinutes(mins);
                    return true;
                }
            }
            if (lower.EndsWith("h") || lower.EndsWith("小时"))
            {
                string numPart = lower.Replace("h", "").Replace("小时", "").Trim();
                double hrs;
                if (double.TryParse(numPart, out hrs) && hrs > 0 && hrs <= 720)
                {
                    targetLocalTime = now.AddHours(hrs);
                    return true;
                }
            }

            // 2. 纯 4 位数字如 "1630" -> "16:30"
            int fourDigit;
            if (s.Length == 4 && int.TryParse(s, out fourDigit))
            {
                int hh = fourDigit / 100;
                int mm = fourDigit % 100;
                if (hh >= 0 && hh <= 23 && mm >= 0 && mm <= 59)
                {
                    DateTime candidate = new DateTime(now.Year, now.Month, now.Day, hh, mm, 0);
                    if (candidate <= now)
                        candidate = candidate.AddDays(1); // 若今天该时刻已过，自动顺延到明天同一时刻
                    targetLocalTime = candidate;
                    return true;
                }
            }

            // 3. "HH:mm" 格式（若今天已过则自动顺延到明天）
            TimeSpan ts;
            if (s.IndexOf('-') < 0 && s.IndexOf('/') < 0 && TimeSpan.TryParse(s, out ts) && ts.TotalHours < 24 && ts.TotalHours >= 0)
            {
                DateTime candidate = now.Date.Add(ts);
                if (candidate <= now)
                    candidate = candidate.AddDays(1);
                targetLocalTime = candidate;
                return true;
            }

            // 4. 完整日期时间 "yyyy-MM-dd HH:mm" 或 "MM-dd HH:mm"
            DateTime parsedDt;
            if (DateTime.TryParse(s, out parsedDt))
            {
                if (parsedDt <= now)
                {
                    errorMsg = "设置的时间已经过去了，请输入未来的时间";
                    return false;
                }
                targetLocalTime = parsedDt;
                return true;
            }

            errorMsg = "格式示例：16:30（时刻） 或 +30m（30分钟后）";
            return false;
        }

        public void Dispose()
        {
            _nextDueTimer.Stop();
            _nextDueTimer.Tick -= NextDueTimer_Tick;
        }
    }
}
