using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cryville.EEW;

namespace Pancakes.CysTerra {
	public sealed class LineWsWorker : WebSocketWorker, ISourceWorker, IHistorySourceWorker {
		const string HistoryHttpUri = "https://api.aloys23.link/api/v1/alert/quake/gq";

		static readonly HttpClient Http = new() {
			Timeout = TimeSpan.FromSeconds(20),
		};

		readonly Dictionary<string, string> _seen = new();
		bool _historyEmitted;

		public LineWsWorker(Uri uri) : base(uri) { }

		public string? GetName([NotNull] ref CultureInfo? culture) => SharedResources.SourceName(ref culture);
		public event Handler<object?>? Received;
		public event Handler<Heartbeat>? Heartbeat;
		public event Handler<Exception>? ErrorEmitted;
		public event AsyncHandler<IEnumerable<IHistoricalEventHolder>>? HistoryReceived;

		protected override async Task OnConnected(CancellationToken cancellationToken) {
			_historyEmitted = false;
			await EmitHistoryAsync(cancellationToken).ConfigureAwait(true);
		}

		protected override async Task Handle(Stream stream, WebSocketMessageType messageType, CancellationToken cancellationToken) {
			if (messageType != WebSocketMessageType.Text) {
				return;
			}
			try {
				using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(true);
				var evt = LineParser.Parse(doc.RootElement);
				if (evt == null) {
					return;
				}
				if (_seen.TryGetValue(evt.UnitId, out var prev) && prev == evt.Fingerprint) {
					return;
				}
				_seen[evt.UnitId] = evt.Fingerprint;
				Received?.Invoke(this, evt);
			}
			catch (JsonException ex) {
				ErrorEmitted?.Invoke(this, ex);
			}
		}

		async Task EmitHistoryAsync(CancellationToken cancellationToken) {
			if (_historyEmitted) {
				return;
			}
			_historyEmitted = true;
			var holders = new List<IHistoricalEventHolder>();
			try {
				using var req = new HttpRequestMessage(HttpMethod.Get, HistoryHttpUri);
				req.Headers.TryAddWithoutValidation("User-Agent", "Pancakes.CysTerra");
				using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
					.ConfigureAwait(true);
				resp.EnsureSuccessStatusCode();
				using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(true);
				using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
					.ConfigureAwait(true);
				if (doc.RootElement.ValueKind != JsonValueKind.Array) {
					throw new InvalidOperationException("Pancakes GQ history is not a JSON array.");
				}
				foreach (var item in doc.RootElement.EnumerateArray()) {
					var evt = LineParser.Parse(item);
					if (evt == null) {
						continue;
					}
					_seen[evt.UnitId] = evt.Fingerprint;
					DateTimeOffset? time = null;
					if (evt.LastUpdatedUtc is DateTime lu) {
						time = new DateTimeOffset(DateTime.SpecifyKind(lu, DateTimeKind.Utc));
					}
					else if (evt.OriginUtc is DateTime o) {
						time = new DateTimeOffset(DateTime.SpecifyKind(o, DateTimeKind.Utc));
					}
					holders.Add(new HistoricalEventHolder(evt, time));
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				throw;
			}
			catch (Exception ex) {
				// 历史拉取失败不致命：仍上报空列表，实时 WS 继续。
				ErrorEmitted?.Invoke(this, new InvalidOperationException("Failed to fetch GQ history.", ex));
			}

			if (HistoryReceived is { } handler) {
				await handler.InvokeAndWaitAllAsync(this, holders, cancellationToken).ConfigureAwait(true);
			}
		}

		protected override void OnHeartbeat() => Heartbeat?.Invoke(this, Cryville.EEW.Heartbeat.Instance);
		protected override void OnError(Exception ex) => ErrorEmitted?.Invoke(this, ex);
	}
}
