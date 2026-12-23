using System.Text.Json;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Infrastructure.Operations;

/// <summary>
/// 全域撥款開關，狀態存在**檔案**（DB 之外）——design/08-launch-fear-list.md §7：DB 還原會讓 DB 內的旗標回到備份當下的值
/// （通常是「開」），開關若放在 DB 裡，還原之後等於悄悄重新開放撥款。
///
/// 規則：
/// - 狀態檔存在 → 照檔案；讀不出來 → **關閉**（fail-closed，不猜）。
/// - 狀態檔不存在 → 看設定 <c>Payouts:DefaultOpen</c>：開發環境設 true；**正式環境預設 false**，必須由維運明確開啟並留稽核紀錄。
/// - 單機檔案，多實例部署時要改成共用儲存（這是目前單機設計的延伸限制，不是刻意選擇）。
/// </summary>
public sealed class FilePayoutGate : IPayoutGate
{
    private sealed record GateState(bool Open, string Reason, DateTimeOffset At);

    private readonly string _path;
    private readonly ILogger<FilePayoutGate> _logger;
    private readonly object _lock = new();
    private GateState _state;

    public FilePayoutGate(IConfiguration configuration, ILogger<FilePayoutGate> logger)
    {
        _logger = logger;
        _path = configuration["Payouts:GateStatePath"]
                ?? Path.Combine(AppContext.BaseDirectory, "data", "payout-gate.json");

        bool defaultOpen = bool.TryParse(configuration["Payouts:DefaultOpen"], out bool parsed) && parsed;
        _state = Load(defaultOpen);
    }

    public bool IsOpen
    {
        get { lock (_lock) { return _state.Open; } }
    }

    public string Description
    {
        get { lock (_lock) { return $"{(_state.Open ? "Open" : "Closed")}：{_state.Reason}（{_state.At:u}）"; } }
    }

    public void Open(string reason) => Set(open: true, reason);

    public void Close(string reason) => Set(open: false, reason);

    private void Set(bool open, string reason)
    {
        lock (_lock)
        {
            _state = new GateState(open, reason, DateTimeOffset.UtcNow);
            Persist(_state);
        }

        _logger.LogWarning("全域撥款開關變更：{State}，原因：{Reason}", open ? "Open" : "Closed", reason);
    }

    private GateState Load(bool defaultOpen)
    {
        try
        {
            if (File.Exists(_path))
            {
                GateState? loaded = JsonSerializer.Deserialize<GateState>(File.ReadAllText(_path));
                if (loaded is not null)
                {
                    return loaded;
                }
            }
            else
            {
                return defaultOpen
                    ? new GateState(true, "沒有狀態檔，依設定 Payouts:DefaultOpen 預設開啟（僅限開發環境）", DateTimeOffset.UtcNow)
                    : new GateState(false, "沒有狀態檔，預設關閉，需維運明確開啟", DateTimeOffset.UtcNow);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "撥款開關狀態檔 {Path} 讀取失敗，依 fail-closed 原則視為關閉", _path);
        }

        return new GateState(false, "狀態檔無法讀取，依 fail-closed 視為關閉", DateTimeOffset.UtcNow);
    }

    private void Persist(GateState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

        // 先寫暫存檔再取代，避免寫到一半 crash 留下半個檔案（讀不出來會被當成關閉，雖然安全但會讓開啟失效）。
        string temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state));
        File.Move(temp, _path, overwrite: true);
    }
}
