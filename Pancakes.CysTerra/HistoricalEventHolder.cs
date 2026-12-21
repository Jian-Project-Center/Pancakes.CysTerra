using System;
using System.Threading;
using System.Threading.Tasks;
using Cryville.EEW;

namespace Pancakes.CysTerra {
	/// <summary>已解析好的历史事件包装，供 CysTerra 拉取历史时调用 GetEventAsync。</summary>
	sealed class HistoricalEventHolder : IHistoricalEventHolder {
		readonly object? _evt;

		public HistoricalEventHolder(object? evt, DateTimeOffset? time) {
			_evt = evt;
			Time = time;
		}

		public DateTimeOffset? Time { get; }

		public Task<object?> GetEventAsync(CancellationToken cancellationToken) =>
			Task.FromResult(_evt);
	}
}
