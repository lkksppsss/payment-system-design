using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Idempotency;
using PaymentSystem.Infrastructure.Authorization;

namespace PaymentSystem.Tests.Infrastructure;

public class FilePspResultSpoolTests
{
    [Fact]
    public void SameKeyAcrossMerchants_DoesNotOverwriteOrDeleteOtherFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "payment-spool-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Payments:SpoolPath"] = directory }).Build();
            var spool = new FilePspResultSpool(config, NullLogger<FilePspResultSpool>.Instance);
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            PspResultSpoolEntry Entry(Guid merchant, string psp) => new("same", merchant, 100, "TWD", 0, psp, true, null,
                DateTimeOffset.UtcNow, IdempotencyOperations.Authorize);
            spool.Append(Entry(a, "psp-a"));
            spool.Append(Entry(b, "psp-b"));
            Assert.Throws<IOException>(() => spool.Append(Entry(a, "replacement")));
            Assert.Equal("psp-a", spool.Find(a, IdempotencyOperations.Authorize, "same")!.PspTransactionId);
            Assert.Equal("psp-b", spool.Find(b, IdempotencyOperations.Authorize, "same")!.PspTransactionId);
            spool.Remove(a, IdempotencyOperations.Authorize, "same");
            Assert.Null(spool.Find(a, IdempotencyOperations.Authorize, "same"));
            Assert.Equal("psp-b", Assert.Single(spool.List()).PspTransactionId);

            // 舊版檔名不重播、不刪、不推測操作。
            var legacyPath = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("legacy"))) + ".json");
            File.WriteAllText(legacyPath, JsonSerializer.Serialize(Entry(a, "legacy-psp") with { IdempotencyKey = "legacy", Operation = null }));
            Assert.Throws<InvalidOperationException>(() => spool.Find(a, IdempotencyOperations.Authorize, "legacy"));
            Assert.Contains(spool.List(), e => e.Operation is null);
            spool.Remove(a, IdempotencyOperations.Authorize, "legacy");
            Assert.True(File.Exists(legacyPath));
            var corrupt = Path.Combine(directory, "broken.json");
            File.WriteAllText(corrupt, "{");
            Assert.Equal(2, spool.List().Count(e => e.Operation is null));
            Assert.True(File.Exists(corrupt));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
