using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FtpSysPro.Core.Logging
{
    public static class LogFilterHelper
    {
        private static readonly Regex StructuredJobTagRegex = new Regex(
            @"(?:\[Job\s+'([^']+)'\]|\bjob\s+'([^']+)')",
            RegexOptions.IgnoreCase);

        private static readonly string[] KnownBracketPrefixes =
        {
            "[INF]", "[WRN]", "[ERR]", "[FTL]", "[DBG]", "[VRB]", "[Job '", "[RESTORE]"
        };

        /// <summary>
        /// Xác định xem một dòng có phải là tiêu đề của bản ghi nhật ký (entry header) hay dòng tiếp nối (stack trace).
        /// Hỗ trợ định dạng Serilog: '2026-11-11 15:53:32.982 +07:00 [INF] ...' hoặc '[Job ...]' hoặc '[INF] ...'
        /// </summary>
        public static bool IsLogEntryHeader(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;

            // Dòng tiếp nối (như Exception stack trace) thường bắt đầu bằng khoảng trắng hoặc tab
            if (char.IsWhiteSpace(line[0])) return false;

            // Định dạng timestamp chuẩn: 'yyyy-MM-dd HH:mm:ss'
            if (line.Length >= 19 &&
                DateTime.TryParseExact(
                    line.Substring(0, 19),
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out _))
            {
                return true;
            }

            // Các thẻ log chuẩn ở đầu dòng
            foreach (var prefix in KnownBracketPrefixes)
            {
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Kiểm tra dòng nhật ký có liên quan đến tác vụ (theo tên hoặc ID) hay không.
        /// Tránh dương tính giả khi tên job ngắn là chuỗi con của tên job khác.
        /// </summary>
        public static bool LineMatchesJob(string line, string jobName, string jobId)
        {
            if (string.IsNullOrEmpty(jobName) && string.IsNullOrEmpty(jobId))
                return true;

            if (string.IsNullOrEmpty(line))
                return false;

            // Khớp chính xác theo JobId (GUID)
            if (!string.IsNullOrEmpty(jobId) &&
                line.IndexOf(jobId, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (string.IsNullOrEmpty(jobName))
                return false;

            // Nếu dòng có tag Job chuẩn ([Job 'X'] hoặc job 'X'), so khớp chính xác tuyệt đối với tên trong tag
            var matches = StructuredJobTagRegex.Matches(line);
            if (matches.Count > 0)
            {
                foreach (Match m in matches)
                {
                    var taggedName = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                    if (string.Equals(taggedName, jobName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }

            // Fallback cho dòng cũ có tên nằm trong dấu nháy đơn: 'TênJob'
            if (line.IndexOf("'" + jobName + "'", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            return false;
        }

        /// <summary>
        /// Kiểm tra dòng nhật ký theo mức độ (0: Tất cả, 1: ERR, 2: WRN, 3: INF).
        /// Ưu tiên khớp chính xác thẻ mức độ chuẩn [ERR]/[FTL]/[WRN]/[INF] để không bị nhiễu bởi nội dung thông điệp.
        /// </summary>
        public static bool LineMatchesLevel(string line, int levelIndex)
        {
            if (levelIndex <= 0) return true;
            if (string.IsNullOrEmpty(line)) return false;

            // Kiểm tra xem dòng có thẻ mức độ chuẩn hay không
            bool hasErrTag = line.IndexOf("[ERR]", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             line.IndexOf("[FTL]", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasWrnTag = line.IndexOf("[WRN]", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasInfTag = line.IndexOf("[INF]", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasDbgTag = line.IndexOf("[DBG]", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             line.IndexOf("[VRB]", StringComparison.OrdinalIgnoreCase) >= 0;

            if (hasErrTag || hasWrnTag || hasInfTag || hasDbgTag)
            {
                switch (levelIndex)
                {
                    case 1: return hasErrTag;
                    case 2: return hasWrnTag;
                    case 3: return hasInfTag;
                    default: return true;
                }
            }

            // Fallback cho dòng không có thẻ mức độ chuẩn (ví dụ stack trace hoặc log cũ)
            if (levelIndex == 1) // ERR
            {
                return line.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       line.IndexOf("Thất bại", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       line.IndexOf("Failed", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            if (levelIndex == 2) // WRN
            {
                return line.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       line.IndexOf("Cảnh báo", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            if (levelIndex == 3) // INF
            {
                return line.IndexOf("Information", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            return true;
        }
    }
}
