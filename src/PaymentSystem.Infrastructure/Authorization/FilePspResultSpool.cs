using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

using PaymentSystem.Domain.Abstractions;

namespace PaymentSystem.Infrastructure.Authorization;

/// <summary>使用範圍化檔名、落盤與不覆寫的重新命名。單機檔案無法涵蓋磁碟損毀。</summary>
public sealed class FilePspResultSpool : IPspResultSpool
{
    private readonly string _directory;
    private readonly ILogger<FilePspResultSpool> _logger;

    public FilePspResultSpool(IConfiguration configuration, ILogger<FilePspResultSpool> logger)
    {
        _logger = logger;
        _directory = configuration["Payments:SpoolPath"] ?? Path.Combine(AppContext.BaseDirectory, "data", "psp-spool");
        Directory.CreateDirectory(_directory);
    }

    public void Append(PspResultSpoolEntry entry)
    {
        string path = PathFor(entry.MerchantPublicId, entry.Operation ?? throw new InvalidOperationException("Unscoped spool entry"), entry.IdempotencyKey);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entry);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: false);
        }
        catch
        {
            // 暫存寫入結果未知，保留 .tmp 供人工檢查。
            _logger.LogCritical("Failed to persist PSP result; inspect temporary spool");
            throw;
        }
    }

    public PspResultSpoolEntry? Find(Guid merchantPublicId, string operation, string idempotencyKey)
    {
        string path = PathFor(merchantPublicId, operation, idempotencyKey);
        if (File.Exists(LegacyPathFor(idempotencyKey)))
            throw new InvalidOperationException("Legacy spool entry requires manual reconciliation");
        if (!File.Exists(path)) return null;
        var entry = Read(path) ?? throw new IOException("Unreadable scoped spool entry");
        if (entry.MerchantPublicId != merchantPublicId || entry.Operation != operation || entry.IdempotencyKey != idempotencyKey)
            throw new InvalidOperationException("Spool identity mismatch");
        return entry;
    }

    public IReadOnlyList<PspResultSpoolEntry> List()
    {
        var entries = new List<PspResultSpoolEntry>();

        foreach (string path in Directory.EnumerateFiles(_directory, "*.json"))
        {
            PspResultSpoolEntry? entry = Read(path);
            if (entry is not null && entry.Operation == PaymentSystem.Domain.Idempotency.IdempotencyOperations.Authorize && path == PathFor(entry.MerchantPublicId, entry.Operation, entry.IdempotencyKey))
            {
                entries.Add(entry);
            }
            else
            {
                _logger.LogCritical("Unscoped or invalid PSP spool file requires manual reconciliation");
                entries.Add(entry is null
                    ? new PspResultSpoolEntry("", Guid.Empty, 0, "", 0, "", false, null, new DateTimeOffset(File.GetLastWriteTimeUtc(path)))
                    : entry with { Operation = null });
            }
        }

        return entries.OrderBy(e => e.SpooledAt).ToList();
    }

    public void Remove(Guid merchantPublicId, string operation, string idempotencyKey)
    {
        string path = PathFor(merchantPublicId, operation, idempotencyKey);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string PathFor(Guid merchantPublicId, string operation, string key) =>
        Path.Combine(_directory, "v2-" + Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { merchantPublicId, operation, key }))) + ".json");

    private string LegacyPathFor(string key) =>
        Path.Combine(_directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");

    private PspResultSpoolEntry? Read(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<PspResultSpoolEntry>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 讀不出來的檔案不能默默丟掉——那可能是一筆已經扣款的授權。留著檔案、記一筆 Critical 讓人看到。
            _logger.LogCritical(ex, "PSP 結果暫存檔 {Path} 讀不出來，需人工查證（可能是一筆已扣款但沒記錄的授權）", path);
            return null;
        }
    }
}
