using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace LogParser
{
    // Reconstructed from IL bytecode of the original LogParser.dll.
    //
    // Adds support for the new XVI log format:
    //
    //  Old format:
    //    yyyy-MM-dd HH:mm:ss.fff [0xTHREAD] message
    //    ^0                      ^24        ^33
    //
    //  New format with timezone (MVDCB / KVDCB / KVGenerator):
    //    yyyy-MM-dd HH:mm:ss.fff -05:00 [0xTHREAD] [Level] message
    //    ^0                      ^24    ^31         ^40     ^52+
    //
    //  New format without timezone (MVPanelSvc):
    //    yyyy-MM-dd HH:mm:ss.fff [0xTHREAD] [Level]  message
    //    ^0                      ^24        ^33       ^46+
    //
    //  SedecalSerial (comma ms separator) - excluded via ExcludedLogFiles.txt,
    //  parsed in fallback mode only.
    //
    // Changes vs original:
    //   - Field offsets computed dynamically instead of hardcoded
    //   - Added "level" column to CSV output (empty for old-format logs)
    //   - Level is extracted only when enclosed in brackets [xxx] to avoid
    //     misidentifying plain-word message beginnings as level tokens
    //   - Timezone offset detection via regex
    //   - Fixed TableControl and KVGenInterface source recognition (both missing in original)
    //   - ParseLogFile logic matches original IL exactly

    public class LogFileParser
    {
        private DateTime       _DateTime;
        private bool           _UseDate;
        private List<LogEntry> _LogEntries;
        private uint           _SequenceNumber;

        public LogFileParser()
        {
            _SequenceNumber = 1;
            _LogEntries     = new List<LogEntry>();
        }

        public DateTime SpecificDate
        {
            get { return _DateTime; }
            set { _DateTime = value; _UseDate = true; }
        }

        public void Sort()  { _LogEntries.Sort(); }
        public void Clear() { _LogEntries.Clear(); }

        public void Write(string fileName)
        {
            FileStream fs = null;
            try
            {
                fs = new FileStream(fileName, FileMode.Create);
                using (var sw = new StreamWriter(fs))
                {
                    // Column order keeps msg at G (column 7) to match LogFileParser.exe conditional formatting.
                    // level (empty for old-format logs) fills F; thread appended after msg.
                    sw.WriteLine("Seq, Src, Date, Time, millisec, level, msg, thread");
                    foreach (var e in _LogEntries)
                    {
                        var parts = new object[]
                        {
                            e.SequenceNumber, ", ",
                            e.Source,         ", ",
                            e.TheDate,        ", ",
                            e.TheTime,        ", ",
                            e.Millisec,       ", ",
                            e.Level,          ", ",
                            e.TheLogMessageNoCommas, ", ",
                            e.ThreadID
                        };
                        sw.WriteLine(string.Concat(parts));
                    }
                }
            }
            finally
            {
                if (fs != null) fs.Dispose();
            }
        }

        private string GetSource(string filePath)
        {
            return Path.GetFileNameWithoutExtension(filePath);
        }

        public void ParseLogFile(string filePath)
        {
            if (!File.Exists(filePath)) return;

            using (var reader = File.OpenText(filePath))
            {
                string         source    = GetSource(filePath);
                List<LogEntry> pending   = new List<LogEntry>();
                LogEntry       prevEntry = null;
                string         line;

                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length <= 31) continue;

                    var entry = new LogEntry(source, line, _SequenceNumber);

                    if (entry.StandardForm)
                    {
                        // Flush pending: assign real datetime and add to output
                        foreach (var p in pending)
                            p.TheDateTime = entry.TheDateTime;
                        foreach (var p in pending)
                        {
                            if (!_UseDate || _DateTime.Date == p.TheDateTime.Date)
                                _LogEntries.Add(p);
                        }
                        pending.Clear();

                        if (!_UseDate || _DateTime.Date == entry.TheDateTime.Date)
                            _LogEntries.Add(entry);

                        _SequenceNumber++;
                        prevEntry = entry;
                    }
                    else
                    {
                        bool isNewSession = entry.Text.IndexOf("New Session") > -1;

                        if (isNewSession || prevEntry == null)
                        {
                            // Hold until the next StandardForm entry provides a datetime
                            pending.Add(entry);
                            _SequenceNumber++;
                            prevEntry = entry;
                        }
                        else
                        {
                            // Inherit datetime from previous entry and add immediately
                            entry.TheDateTime = prevEntry.TheDateTime;
                            if (!_UseDate || _DateTime.Date == entry.TheDateTime.Date)
                                _LogEntries.Add(entry);
                            _SequenceNumber++;
                            prevEntry = entry;
                        }
                    }
                }

                // Flush any pending entries left at end of file (e.g. New Session with no
                // following StandardForm line). DateTime stays MinValue - add unconditionally
                // since we have no date to filter against.
                foreach (var p in pending)
                    _LogEntries.Add(p);
            }
        }
    }

    // ---------------------------------------------------------------

    public class LogEntry : IComparable<LogEntry>
    {
        // Nested enum - exactly as in the original (LogEntry/ESource)
        public enum ESource
        {
            XVICANLogger    = 0,
            CANServer       = 1,
            XIMDigitalInputs= 2,
            Gantry          = 3,
            TableControl    = 4,
            KVDCB           = 5,
            MVDCB           = 6,
            KVGenerator     = 7,
            KVGenInterface  = 8,
            KVCollimator    = 9,
            KVPanelLat      = 10,
            KVPanelLong     = 11,
            MVPanelLong     = 12,
            Linac           = 13,
            InhibitManager  = 14,
            ContextManager  = 15,
            DICOMSCPstatus  = 16,
            DICOMSCUstatus  = 17,
            acqEngine       = 18,
            AcquisitionDlg  = 19,
            SRI             = 20,
            Unknown         = 21
        }

        private string   _Source;
        private ESource  _ESource;
        private string   _Text;
        private DateTime _DateTime;
        private uint     _SequenceNumber;
        private bool     _StandardForm;

        private int _threadOffset;
        private int _levelStart;   // first char of level field; -1 = no level
        private int _levelEnd;     // exclusive end of level field
        private int _msgOffset;    // first char of message text

        private static readonly string[] TimestampFormats = new[]
        {
            "yyyy-MM-dd HH:mm:ss.fff",
            "yyyy-MM-dd HH:mm:ss,fff",   // SedecalSerial comma separator
        };

        public LogEntry(string source, string text, uint sequenceNumber)
        {
            _Source         = source;
            _SequenceNumber = sequenceNumber;
            _Text           = text;
            _StandardForm   = true;
            _ESource        = ESource.Unknown;
            _levelStart     = -1;
            _levelEnd       = -1;
            _threadOffset   = 24;
            _msgOffset      = 33;   // default: old format

            // 1. Parse timestamp (first 23 chars)
            try
            {
                string ts = text.Substring(0, 23).Replace(',', '.');
                _DateTime = DateTime.ParseExact(
                    ts, TimestampFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None);
            }
            catch
            {
                _StandardForm = false;
                _msgOffset    = 0;
                goto done;
            }

            // 2. Detect timezone offset " -05:00 " at positions 23-30
            {
                bool hasTimezone = text.Length > 30
                    && Regex.IsMatch(text.Substring(23, 8), @"^ [+-]\d{2}:\d{2} $");
                _threadOffset = hasTimezone ? 31 : 24;
            }

            // 3. Find position after thread [0xXXXX] field
            {
                int afterThread = FindAfterBracket(text, _threadOffset);

                // Both old and new formats have [Level] after thread: [0xTHREAD] [Level] message
                if (afterThread < text.Length && text[afterThread] == '[')
                {
                    int close = text.IndexOf(']', afterThread);
                    if (close >= 0)
                    {
                        _levelStart = afterThread;
                        _levelEnd   = close + 1;
                        _msgOffset  = SkipSpaces(text, _levelEnd);
                    }
                    else
                    {
                        _msgOffset = afterThread;
                    }
                }
                else
                {
                    _msgOffset = afterThread;
                }
            }

            done:
            _ESource = DetectSource(_Source);
        }

        private static int FindAfterBracket(string s, int offset)
        {
            if (offset >= s.Length) return offset;
            if (s[offset] == '[')
            {
                int close = s.IndexOf(']', offset);
                if (close >= 0)
                    return (close + 1 < s.Length && s[close + 1] == ' ')
                        ? close + 2
                        : close + 1;
            }
            int sp = s.IndexOf(' ', offset);
            return sp >= 0 ? sp + 1 : s.Length;
        }

        private static int SkipSpaces(string s, int offset)
        {
            while (offset < s.Length && s[offset] == ' ') offset++;
            return offset;
        }

        private static ESource DetectSource(string source)
        {
            var sc = StringComparison.OrdinalIgnoreCase;
            if (source.StartsWith("XVICANLogger",     sc)) return ESource.XVICANLogger;
            if (source.StartsWith("CANServer",        sc)) return ESource.CANServer;
            if (source.StartsWith("XIMDigitalInputs", sc)) return ESource.XIMDigitalInputs;
            if (source.StartsWith("Gantry",           sc)) return ESource.Gantry;
            if (source.StartsWith("TableControl",     sc)) return ESource.TableControl;
            if (source.StartsWith("KVDCB",            sc)) return ESource.KVDCB;
            if (source.StartsWith("MVDCB",            sc)) return ESource.MVDCB;
            if (source.StartsWith("KVGenerator",      sc)) return ESource.KVGenerator;
            if (source.StartsWith("KVGenInterface",   sc)) return ESource.KVGenInterface;
            if (source.StartsWith("KVCollimator",     sc)) return ESource.KVCollimator;
            if (source.StartsWith("KVPanelLat",       sc)) return ESource.KVPanelLat;
            if (source.StartsWith("KVPanelLong",      sc)) return ESource.KVPanelLong;
            if (source.StartsWith("MVPanelLong",      sc)) return ESource.MVPanelLong;
            if (source.StartsWith("MVPanelSvc",       sc)) return ESource.MVPanelLong;
            if (source.StartsWith("Linac",            sc)) return ESource.Linac;
            if (source.StartsWith("InhibitManager",   sc)) return ESource.InhibitManager;
            if (source.StartsWith("ContextManager",   sc)) return ESource.ContextManager;
            if (source.StartsWith("acqEngine",        sc)) return ESource.acqEngine;
            if (source.StartsWith("AcquisitionDlg",   sc)) return ESource.AcquisitionDlg;
            if (source.StartsWith("SRI",              sc)) return ESource.SRI;
            return ESource.Unknown;
        }

        public bool     StandardForm   => _StandardForm;
        public string   Source         => _Source;
        public uint     SequenceNumber => _SequenceNumber;
        public string   Text           => _Text;

        public DateTime TheDateTime
        {
            get { return _DateTime; }
            set { _DateTime = value; }
        }

        public string TheDate
        {
            get
            {
                if (_StandardForm) return _Text.Substring(0, 10);
                return _DateTime == DateTime.MinValue
                    ? "" : _DateTime.ToString("yyyy-MM-dd");
            }
        }

        public string TheTime
        {
            get
            {
                if (_StandardForm) return _Text.Substring(11, 8);
                return _DateTime == DateTime.MinValue
                    ? "" : _DateTime.ToString("HH:mm:ss");
            }
        }

        public string Millisec
        {
            get
            {
                if (_StandardForm) return _Text.Substring(20, 3);
                return _DateTime == DateTime.MinValue
                    ? "" : _DateTime.ToString("fff");
            }
        }

        // Extracts exactly 8 chars - same as original Substring(threadOffset, 8)
        public string ThreadID
        {
            get
            {
                if (!_StandardForm) return "";
                int len = Math.Min(8, _Text.Length - _threadOffset);
                return len > 0 ? _Text.Substring(_threadOffset, len) : "";
            }
        }

        // NEW: log severity/category from new-format logs.
        // Examples: "[Undefined]", "[Warning]", "[Error]", "[Information]"
        // Empty for old-format logs (no level field in that format).
        public string Level
        {
            get
            {
                if (!_StandardForm || _levelStart < 0 || _levelEnd <= _levelStart)
                    return "";
                return _Text.Substring(_levelStart, _levelEnd - _levelStart);
            }
        }

        public string TheLogMessageNoCommas
        {
            get
            {
                string msg;
                if (_msgOffset > 0 && _msgOffset < _Text.Length)
                    msg = _Text.Substring(_msgOffset);
                else if (!_StandardForm || _msgOffset == 0)
                    msg = _Text;
                else
                    msg = "";
                return msg.Replace(',', ' ').Replace('\t', ' ');
            }
        }

        public int CompareTo(LogEntry other)
        {
            int r = _DateTime.CompareTo(other._DateTime);
            if (r != 0) return r;
            r = _ESource.CompareTo(other._ESource);
            if (r != 0) return r;
            return _SequenceNumber.CompareTo(other._SequenceNumber);
        }
    }
}
