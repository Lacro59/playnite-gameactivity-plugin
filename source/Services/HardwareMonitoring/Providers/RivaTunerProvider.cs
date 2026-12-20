using CommonPluginsShared;
using GameActivity.Services.HardwareMonitoring.Core;
using GameActivity.Services.HardwareMonitoring.Models;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

// ============================================================================
// RivaTunerSDKProvider.cs - Using official RTSS SDK (if available)
// ============================================================================
namespace GameActivity.Services.HardwareMonitoring.Providers
{
	public class RivaTunerProvider : BaseHardwareProvider
	{
		private const string RTSS_SHARED_MEMORY_NAME = "RTSSSharedMemoryV2";
		private const uint RTSS_SIGNATURE = 0x52545353; // 'RTSS'

		// Constants for RTSS offsets
		private const int HEADER_APP_ENTRY_SIZE_OFFSET = 8;
		private const int HEADER_APP_ENTRY_OFFSET_OFFSET = 12;
		private const int HEADER_APP_ENUM_OFFSET_OFFSET = 16;

		private const int HEADER_VERSION_OFFSET = 4;
		private const int HEADER_FOREGROUND_PID_OFFSET = 68; // RTSS shared memory v2.16+
		private const int APP_ENTRY_TIME0_OFFSET = 268;
		private const int APP_ENTRY_TIME1_OFFSET = 272;
		private const int APP_ENTRY_FRAMES_OFFSET = 276;

		private MemoryMappedFile _memoryMappedFile;
		private MemoryMappedViewAccessor _accessor;

		public override string ProviderName => "RivaTuner";

		public override ProviderCapabilities Capabilities => new ProviderCapabilities
		{
			SupportedMetrics = MetricType.FPS,
			Priority = 5,
			RequiresExternalApp = true
		};

		protected override bool InitializeInternal()
		{
            try
            {
				_memoryMappedFile = MemoryMappedFile.OpenExisting(RTSS_SHARED_MEMORY_NAME, MemoryMappedFileRights.Read);
				_accessor = _memoryMappedFile.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

				if (_accessor.ReadUInt32(0) != RTSS_SIGNATURE) return false;

				logger.Info($"[{ProviderName}] Successfully connected to RTSS Shared Memory.");
				return true;
			}
			catch (Exception)
            {
				logger.Warn($"[{ProviderName}] RTSS not found or not running.");
				return false;
			}
		}

		protected override HardwareMetrics GetMetricsInternal()
		{
			var metrics = new HardwareMetrics();
			try
			{
				if (_accessor == null) return metrics;

				metrics.FPS = ReadFps(_accessor);
			}
			catch (Exception ex)
			{
				logger.Error(ex, $"[{ProviderName}] Error polling RTSS metrics");
			}

			return metrics;
		}

		internal static int? ReadFps(MemoryMappedViewAccessor view)
		{
			uint size = view.ReadUInt32(HEADER_APP_ENTRY_SIZE_OFFSET);
			uint start = view.ReadUInt32(HEADER_APP_ENTRY_OFFSET_OFFSET);
			uint count = view.ReadUInt32(HEADER_APP_ENUM_OFFSET_OFFSET);
			if (size < APP_ENTRY_FRAMES_OFFSET + sizeof(uint) || count > (view.Capacity - start) / size)
				return null;

			uint foreground = view.ReadUInt32(HEADER_VERSION_OFFSET) >= 0x00020010
				? view.ReadUInt32(HEADER_FOREGROUND_PID_OFFSET) : 0;
			int? single = null;
			bool ambiguous = false;
			for (uint i = 0; i < count; i++)
			{
				long offset = start + (long)i * size;
				uint pid = view.ReadUInt32(offset);
				if (pid == 0 || (foreground != 0 && pid != foreground)) continue;

				// RTSS SDK: use the measurement interval, not the last frame duration.
				uint t0 = view.ReadUInt32(offset + APP_ENTRY_TIME0_OFFSET);
				uint t1 = view.ReadUInt32(offset + APP_ENTRY_TIME1_OFFSET);
				uint frames = view.ReadUInt32(offset + APP_ENTRY_FRAMES_OFFSET);
				uint elapsed = unchecked(t1 - t0);
				if (t0 == 0 || elapsed == 0 || frames == 0) continue;

				double fps = Math.Round(1000.0 * frames / elapsed);
				if (fps < 1 || fps > 1000) continue;
				if (foreground != 0) return (int)fps;

				// Older RTSS versions may not identify the foreground application.
				if (single.HasValue) ambiguous = true;
				single = (int)fps;
			}
			return ambiguous ? null : single;
		}

		protected override void DisposeInternal()
		{
			_accessor?.Dispose();
			_memoryMappedFile?.Dispose();
		}
	}
}
