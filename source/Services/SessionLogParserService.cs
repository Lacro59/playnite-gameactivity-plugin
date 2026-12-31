using CommonPlayniteShared;
using CommonPluginsShared;
using GameActivity.Models;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GameActivity.Services
{
	/// <summary>
	/// Outcome of parsing Playnite extension logs into time-only GameActivity sessions.
	/// </summary>
	public class SessionLogParseResult
	{
		/// <summary>Reconstructed games keyed by Playnite identifier.</summary>
		public Dictionary<Guid, GameActivities> Games { get; set; }

		/// <summary>Number of log files successfully opened.</summary>
		public int FilesRead { get; set; }

		/// <summary>Number of reconstructed sessions across every game.</summary>
		public int SessionsReconstructed { get; set; }

		/// <summary>Number of GameActivity lines that looked relevant but could not be parsed.</summary>
		public int AmbiguousLines { get; set; }
	}

	/// <summary>
	/// Reconstructs time-only sessions from <c>extensions.log</c>, rotated <c>extensions.*.log</c> archives,
	/// or a user-selected log file. Supports the current <c>Session:</c> format and older lines without it.
	/// </summary>
	public static class SessionLogParserService
	{
		private const string GameActivityMarker = "GameActivity#";
		private const string CurrentLogFileName = "extensions.log";
		private const string RotatedLogSearchPattern = "extensions.*.log";

		private static readonly ILogger Logger = LogManager.GetLogger();
		private static readonly Regex TimestampRegex = new Regex(
			@"^(?<day>\d{2})-(?<month>\d{2}) (?<hour>\d{2}):(?<minute>\d{2}):(?<second>\d{2})\.(?<fraction>\d{3})\|",
			RegexOptions.Compiled | RegexOptions.CultureInvariant);
		private static readonly Regex GameIdRegex = new Regex(
			@"(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
			RegexOptions.Compiled | RegexOptions.CultureInvariant);
		private static readonly Regex SessionRegex = new Regex(
			@"Session:(?<session>[0-9a-fA-F]{32}-\d+|unknown)",
			RegexOptions.Compiled | RegexOptions.CultureInvariant);
		private static readonly Regex ElapsedRegex = new Regex(
			@"ElapsedSeconds:(?<elapsed>\d+)",
			RegexOptions.Compiled | RegexOptions.CultureInvariant);
		private static readonly Regex SessionTicksRegex = new Regex(
			@"^(?<guid>[0-9a-fA-F]{32})-(?<ticks>\d+)$",
			RegexOptions.Compiled | RegexOptions.CultureInvariant);

		private static GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

		/// <summary>
		/// Lists the current Playnite <c>extensions.log</c> and rotated archives from the configuration folder.
		/// </summary>
		/// <returns>Existing log paths ordered from oldest to newest.</returns>
		public static IList<string> ListDefaultLogFiles()
		{
			List<string> files = new List<string>();
			string configurationPath = ResolveConfigurationPath();
			if (string.IsNullOrEmpty(configurationPath) || !Directory.Exists(configurationPath))
			{
				Logger.Warn("[SessionLog][list] skipped reason=configuration-path-missing");
				return files;
			}

			try
			{
				string currentPath = Path.Combine(configurationPath, CurrentLogFileName);
				if (File.Exists(currentPath))
				{
					files.Add(currentPath);
				}

				foreach (string rotatedPath in Directory.GetFiles(configurationPath, RotatedLogSearchPattern))
				{
					if (!files.Contains(rotatedPath, StringComparer.OrdinalIgnoreCase))
					{
						files.Add(rotatedPath);
					}
				}
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase?.PluginName);
				return new List<string>();
			}

			return files
				.OrderBy(path => File.GetLastWriteTimeUtc(path))
				.ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		/// <summary>
		/// Parses the default Playnite configuration logs.
		/// </summary>
		/// <returns>Reconstructed sessions and parse counters.</returns>
		public static SessionLogParseResult ParseDefaultLogs()
		{
			return ParseLogFiles(ListDefaultLogFiles());
		}

		/// <summary>
		/// Parses one log file.
		/// </summary>
		/// <param name="path">Absolute log path.</param>
		/// <returns>Reconstructed sessions and parse counters.</returns>
		public static SessionLogParseResult ParseLogFile(string path)
		{
			return ParseLogFiles(new[] { path });
		}

		/// <summary>
		/// Parses the given log files from oldest to newest and reconstructs completed sessions.
		/// </summary>
		/// <param name="paths">Absolute log paths.</param>
		/// <returns>Reconstructed sessions and parse counters. Never null.</returns>
		public static SessionLogParseResult ParseLogFiles(IEnumerable<string> paths)
		{
			SessionLogParseResult result = new SessionLogParseResult
			{
				Games = new Dictionary<Guid, GameActivities>()
			};

			List<string> files = (paths ?? Enumerable.Empty<string>())
				.Where(path => !string.IsNullOrWhiteSpace(path))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();

			ParseState state = new ParseState();
			Common.LogDebug($"[SessionLog][parse] start files={files.Count}");

			foreach (string path in files)
			{
				if (!File.Exists(path))
				{
					Logger.Warn($"[SessionLog][parse] skipped reason=missing file={Path.GetFileName(path)}");
					continue;
				}

				try
				{
					ParseFile(path, state);
					result.FilesRead++;
				}
				catch (Exception ex)
				{
					Logger.Warn($"[SessionLog][parse] failed file={Path.GetFileName(path)}");
					Common.LogError(ex, false, true, PluginDatabase?.PluginName);
				}
			}

			FlushPendingReceived(state);
			result.Games = state.Games;
			result.SessionsReconstructed = state.SessionsReconstructed;
			result.AmbiguousLines = state.AmbiguousLines;

			Logger.Info(
				$"[SessionLog][parse] files={result.FilesRead} games={result.Games.Count} sessions={result.SessionsReconstructed} ambiguous={result.AmbiguousLines}");
			return result;
		}

		private static void ParseFile(string path, ParseState state)
		{
			List<LogLine> lines = ReadLogLines(path);
			AssignLocalTimestamps(lines, File.GetLastWriteTime(path));

			foreach (LogLine line in lines)
			{
				ParseGameActivityLine(line, state);
			}

			Common.LogDebug($"[SessionLog][parse] file={Path.GetFileName(path)} lines={lines.Count}");
		}

		private static List<LogLine> ReadLogLines(string path)
		{
			List<LogLine> lines = new List<LogLine>();
			using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
			using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
			{
				string raw;
				while ((raw = reader.ReadLine()) != null)
				{
					LogLine line = new LogLine { Raw = raw };
					Match timestamp = TimestampRegex.Match(raw);
					if (timestamp.Success)
					{
						line.HasTimestamp = true;
						line.Day = int.Parse(timestamp.Groups["day"].Value, CultureInfo.InvariantCulture);
						line.Month = int.Parse(timestamp.Groups["month"].Value, CultureInfo.InvariantCulture);
						line.Hour = int.Parse(timestamp.Groups["hour"].Value, CultureInfo.InvariantCulture);
						line.Minute = int.Parse(timestamp.Groups["minute"].Value, CultureInfo.InvariantCulture);
						line.Second = int.Parse(timestamp.Groups["second"].Value, CultureInfo.InvariantCulture);
						line.Millisecond = int.Parse(timestamp.Groups["fraction"].Value, CultureInfo.InvariantCulture);
					}

					lines.Add(line);
				}
			}

			return lines;
		}

		private static void AssignLocalTimestamps(List<LogLine> lines, DateTime fileLastWriteLocal)
		{
			int lastIndex = -1;
			for (int i = lines.Count - 1; i >= 0; i--)
			{
				if (lines[i].HasTimestamp)
				{
					lastIndex = i;
					break;
				}
			}

			if (lastIndex < 0)
			{
				return;
			}

			LogLine last = lines[lastIndex];
			int year = fileLastWriteLocal.Year;
			if (last.Month > fileLastWriteLocal.Month
				|| (last.Month == fileLastWriteLocal.Month && last.Day > fileLastWriteLocal.Day + 1))
			{
				year--;
			}

			int previousMonth = last.Month;
			DateTime? previousLocal = null;
			for (int i = lastIndex; i >= 0; i--)
			{
				LogLine line = lines[i];
				if (!line.HasTimestamp)
				{
					continue;
				}

				if (line.Month > previousMonth)
				{
					year--;
				}

				line.LocalTime = CreateLocalTime(year, line);
				previousMonth = line.Month;
				previousLocal = line.LocalTime;
			}

			DateTime fallback = previousLocal ?? fileLastWriteLocal;
			foreach (LogLine line in lines)
			{
				if (line.LocalTime.HasValue)
				{
					fallback = line.LocalTime.Value;
				}
				else
				{
					line.LocalTime = fallback;
				}
			}
		}

		private static DateTime CreateLocalTime(int year, LogLine line)
		{
			try
			{
				return new DateTime(year, line.Month, line.Day, line.Hour, line.Minute, line.Second, line.Millisecond, DateTimeKind.Local);
			}
			catch (ArgumentOutOfRangeException)
			{
				return new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Local);
			}
		}

		private static void ParseGameActivityLine(LogLine line, ParseState state)
		{
			string raw = line.Raw ?? string.Empty;
			int markerIndex = raw.IndexOf(GameActivityMarker, StringComparison.Ordinal);
			if (markerIndex < 0)
			{
				return;
			}

			int messageIndex = raw.IndexOf(':', markerIndex + GameActivityMarker.Length);
			if (messageIndex < 0 || messageIndex + 1 >= raw.Length)
			{
				return;
			}

			string message = raw.Substring(messageIndex + 1);
			if (message.StartsWith("OnGameStarted skipped", StringComparison.Ordinal)
				|| message.StartsWith("OnGameStopped:", StringComparison.Ordinal))
			{
				return;
			}

			if (message.StartsWith("OnGameStarted - ", StringComparison.Ordinal))
			{
				HandleStarted(message, line, state);
				return;
			}

			if (message.StartsWith("OnGameStopped completed - ", StringComparison.Ordinal))
			{
				HandleStopped(message, line, state, true);
				return;
			}

			if (message.StartsWith("OnGameStopped received - ", StringComparison.Ordinal))
			{
				HandleStopped(message, line, state, false);
				return;
			}

			if (message.IndexOf("OnGameStopped", StringComparison.Ordinal) >= 0
				&& message.IndexOf("ElapsedSeconds:", StringComparison.Ordinal) >= 0)
			{
				HandleStopped(message, line, state, true);
			}
		}

		private static void HandleStarted(string message, LogLine line, ParseState state)
		{
			Guid gameId;
			string gameName;
			string sessionId;
			if (!TryReadGame(message, out gameId, out gameName, out sessionId))
			{
				state.AmbiguousLines++;
				Common.LogDebug("[SessionLog][parse] ambiguous started");
				return;
			}

			OpenSession open = new OpenSession
			{
				GameId = gameId,
				GameName = gameName,
				SessionId = sessionId,
				StartUtc = ResolveStartUtc(sessionId, line)
			};

			if (!string.IsNullOrEmpty(sessionId) && !string.Equals(sessionId, "unknown", StringComparison.OrdinalIgnoreCase))
			{
				state.OpenBySession[sessionId] = open;
			}

			Queue<OpenSession> queue;
			if (!state.OpenByGame.TryGetValue(gameId, out queue))
			{
				queue = new Queue<OpenSession>();
				state.OpenByGame[gameId] = queue;
			}

			queue.Enqueue(open);
		}

		private static void HandleStopped(string message, LogLine line, ParseState state, bool completed)
		{
			Guid gameId;
			string gameName;
			string sessionId;
			if (!TryReadGame(message, out gameId, out gameName, out sessionId))
			{
				state.AmbiguousLines++;
				Common.LogDebug("[SessionLog][parse] ambiguous stopped");
				return;
			}

			ulong elapsedSeconds;
			if (!TryReadElapsed(message, out elapsedSeconds))
			{
				state.AmbiguousLines++;
				Common.LogDebug($"[SessionLog][parse] ambiguous elapsed gameId={gameId}");
				return;
			}

			if (!completed)
			{
				PendingStop pending = new PendingStop
				{
					GameId = gameId,
					GameName = gameName,
					SessionId = sessionId,
					ElapsedSeconds = elapsedSeconds,
					StopUtc = ToUtc(line.LocalTime)
				};
				string pendingKey = BuildPendingKey(gameId, sessionId);
				state.PendingReceived[pendingKey] = pending;
				return;
			}

			string completedKey = BuildPendingKey(gameId, sessionId);
			state.PendingReceived.Remove(completedKey);
			CommitSession(state, gameId, gameName, sessionId, elapsedSeconds, ToUtc(line.LocalTime));
		}

		private static void FlushPendingReceived(ParseState state)
		{
			foreach (PendingStop pending in state.PendingReceived.Values.ToList())
			{
				Common.LogDebug($"[SessionLog][parse] orphan-received gameId={pending.GameId} elapsedSeconds={pending.ElapsedSeconds}");
				CommitSession(state, pending.GameId, pending.GameName, pending.SessionId, pending.ElapsedSeconds, pending.StopUtc);
			}

			state.PendingReceived.Clear();
		}

		private static void CommitSession(
			ParseState state,
			Guid gameId,
			string gameName,
			string sessionId,
			ulong elapsedSeconds,
			DateTime stopUtc)
		{
			string identity = BuildSessionIdentity(gameId, sessionId, stopUtc, elapsedSeconds);
			if (!state.SeenSessions.Add(identity))
			{
				return;
			}

			OpenSession open = TakeOpenSession(state, gameId, sessionId);
			DateTime startUtc = open?.StartUtc ?? DateTime.MinValue;
			if (startUtc == DateTime.MinValue)
			{
				startUtc = ResolveStartUtc(sessionId, null);
			}

			if (startUtc == DateTime.MinValue && stopUtc != DateTime.MinValue)
			{
				startUtc = stopUtc.AddSeconds(-(double)elapsedSeconds);
			}

			if (startUtc == DateTime.MinValue)
			{
				state.AmbiguousLines++;
				Common.LogDebug($"[SessionLog][parse] skipped reason=missing-start gameId={gameId}");
				return;
			}

			GameActivities game = GetOrCreateGame(state, gameId, gameName);
			game.Items.Add(CreateTimeOnlySession(gameId, startUtc, elapsedSeconds));
			state.SessionsReconstructed++;
		}

		private static OpenSession TakeOpenSession(ParseState state, Guid gameId, string sessionId)
		{
			if (!string.IsNullOrEmpty(sessionId)
				&& !string.Equals(sessionId, "unknown", StringComparison.OrdinalIgnoreCase))
			{
				OpenSession bySession;
				if (state.OpenBySession.TryGetValue(sessionId, out bySession))
				{
					state.OpenBySession.Remove(sessionId);
					RemoveQueuedSession(state, gameId, bySession);
					return bySession;
				}
			}

			Queue<OpenSession> queue;
			if (state.OpenByGame.TryGetValue(gameId, out queue) && queue.Count > 0)
			{
				OpenSession open = queue.Dequeue();
				if (!string.IsNullOrEmpty(open.SessionId))
				{
					state.OpenBySession.Remove(open.SessionId);
				}

				return open;
			}

			return null;
		}

		private static void RemoveQueuedSession(ParseState state, Guid gameId, OpenSession target)
		{
			Queue<OpenSession> queue;
			if (!state.OpenByGame.TryGetValue(gameId, out queue) || queue.Count == 0)
			{
				return;
			}

			Queue<OpenSession> remaining = new Queue<OpenSession>();
			while (queue.Count > 0)
			{
				OpenSession current = queue.Dequeue();
				if (!object.ReferenceEquals(current, target))
				{
					remaining.Enqueue(current);
				}
			}

			state.OpenByGame[gameId] = remaining;
		}

		private static GameActivities GetOrCreateGame(ParseState state, Guid gameId, string gameName)
		{
			GameActivities game;
			if (state.Games.TryGetValue(gameId, out game))
			{
				if (string.IsNullOrEmpty(game.Name) && !string.IsNullOrEmpty(gameName))
				{
					game.Name = gameName;
				}

				return game;
			}

			Game libraryGame = API.Instance?.Database?.Games?.Get(gameId);
			game = new GameActivities
			{
				Id = gameId,
				Name = libraryGame?.Name ?? gameName ?? gameId.ToString(),
				Items = new List<Activity>()
			};
			state.Games[gameId] = game;
			return game;
		}

		private static Activity CreateTimeOnlySession(Guid gameId, DateTime startUtc, ulong elapsedSeconds)
		{
			Game libraryGame = API.Instance?.Database?.Games?.Get(gameId);
			return new Activity
			{
				DateSession = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc),
				ElapsedSeconds = elapsedSeconds,
				Details = new List<ActivityDetailsData>(),
				IdConfiguration = -1,
				SourceID = libraryGame?.SourceId ?? default(Guid),
				PlatformIDs = libraryGame?.PlatformIds ?? new List<Guid>()
			};
		}

		private static bool TryReadGame(string message, out Guid gameId, out string gameName, out string sessionId)
		{
			gameId = Guid.Empty;
			gameName = null;
			sessionId = null;

			Match gameMatch = GameIdRegex.Match(message ?? string.Empty);
			if (!gameMatch.Success || !Guid.TryParse(gameMatch.Groups["id"].Value, out gameId))
			{
				return false;
			}

			int nameStart = message.IndexOf(" - ", StringComparison.Ordinal);
			if (nameStart >= 0)
			{
				nameStart += 3;
				int nameEnd = message.LastIndexOf(" - " + gameMatch.Groups["id"].Value, StringComparison.OrdinalIgnoreCase);
				if (nameEnd > nameStart)
				{
					gameName = message.Substring(nameStart, nameEnd - nameStart);
				}
			}

			Match sessionMatch = SessionRegex.Match(message);
			if (sessionMatch.Success)
			{
				sessionId = sessionMatch.Groups["session"].Value;
			}

			return true;
		}

		private static bool TryReadElapsed(string message, out ulong elapsedSeconds)
		{
			elapsedSeconds = 0;
			Match match = ElapsedRegex.Match(message ?? string.Empty);
			return match.Success
				&& ulong.TryParse(match.Groups["elapsed"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out elapsedSeconds);
		}

		private static DateTime ResolveStartUtc(string sessionId, LogLine startLine)
		{
			if (!string.IsNullOrEmpty(sessionId))
			{
				Match ticksMatch = SessionTicksRegex.Match(sessionId);
				long ticks;
				if (ticksMatch.Success
					&& long.TryParse(ticksMatch.Groups["ticks"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)
					&& ticks > 0
					&& ticks <= DateTime.MaxValue.Ticks)
				{
					return DateTime.SpecifyKind(new DateTime(ticks), DateTimeKind.Utc);
				}
			}

			return ToUtc(startLine?.LocalTime);
		}

		private static DateTime ToUtc(DateTime? localTime)
		{
			if (!localTime.HasValue)
			{
				return DateTime.MinValue;
			}

			DateTime value = localTime.Value;
			if (value.Kind == DateTimeKind.Utc)
			{
				return value;
			}

			return DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime();
		}

		private static string BuildPendingKey(Guid gameId, string sessionId)
		{
			if (!string.IsNullOrEmpty(sessionId) && !string.Equals(sessionId, "unknown", StringComparison.OrdinalIgnoreCase))
			{
				return sessionId;
			}

			return gameId.ToString("N");
		}

		private static string BuildSessionIdentity(Guid gameId, string sessionId, DateTime stopUtc, ulong elapsedSeconds)
		{
			if (!string.IsNullOrEmpty(sessionId) && !string.Equals(sessionId, "unknown", StringComparison.OrdinalIgnoreCase))
			{
				return sessionId;
			}

			return gameId.ToString("N") + "|" + stopUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + elapsedSeconds.ToString(CultureInfo.InvariantCulture);
		}

		private static string ResolveConfigurationPath()
		{
			string configurationPath = API.Instance?.Paths?.ConfigurationPath;
			if (!string.IsNullOrEmpty(configurationPath))
			{
				return configurationPath;
			}

			return PlaynitePaths.ConfigRootPath;
		}

		private class ParseState
		{
			public Dictionary<Guid, GameActivities> Games { get; } = new Dictionary<Guid, GameActivities>();
			public Dictionary<string, OpenSession> OpenBySession { get; } = new Dictionary<string, OpenSession>(StringComparer.OrdinalIgnoreCase);
			public Dictionary<Guid, Queue<OpenSession>> OpenByGame { get; } = new Dictionary<Guid, Queue<OpenSession>>();
			public Dictionary<string, PendingStop> PendingReceived { get; } = new Dictionary<string, PendingStop>(StringComparer.OrdinalIgnoreCase);
			public HashSet<string> SeenSessions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			public int SessionsReconstructed { get; set; }
			public int AmbiguousLines { get; set; }
		}

		private class OpenSession
		{
			public Guid GameId { get; set; }
			public string GameName { get; set; }
			public string SessionId { get; set; }
			public DateTime StartUtc { get; set; }
		}

		private class PendingStop
		{
			public Guid GameId { get; set; }
			public string GameName { get; set; }
			public string SessionId { get; set; }
			public ulong ElapsedSeconds { get; set; }
			public DateTime StopUtc { get; set; }
		}

		private class LogLine
		{
			public string Raw { get; set; }
			public bool HasTimestamp { get; set; }
			public int Day { get; set; }
			public int Month { get; set; }
			public int Hour { get; set; }
			public int Minute { get; set; }
			public int Second { get; set; }
			public int Millisecond { get; set; }
			public DateTime? LocalTime { get; set; }
		}
	}
}
