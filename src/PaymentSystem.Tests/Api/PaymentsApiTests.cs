using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PaymentSystem.Domain.Abstractions;
using PaymentSystem.Domain.Payments;
using PaymentSystem.Tests.TestKit;

namespace PaymentSystem.Tests.Api;

public class PaymentsApiTests
{
    [Fact]
    public async Task MerchantCannotReadOrCaptureAnotherPayment_OrImpersonateOperator()
    {
        var merchants = new InMemoryMerchantRepository();
        var owner = merchants.Add("A");
        var other = merchants.Add("B");
        var payments = new InMemoryPaymentRepository();
        var payment = PaymentBuilder.InStatus(PaymentStatus.Authorized, merchantId: owner.Id);
        payments.Save(payment);
        var key = Guid.NewGuid().ToString("N");
        var otherKey = Guid.NewGuid().ToString("N");
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting($"Demo:MerchantKeys:{owner.PublicId:D}", key);
            builder.UseSetting($"Demo:MerchantKeys:{other.PublicId:D}", otherKey);
            builder.UseSetting("Demo:OperatorKey", Guid.NewGuid().ToString("N"));
            builder.ConfigureServices(s =>
            {
                s.RemoveAll<IHostedService>();
                s.AddSingleton<IMerchantRepository>(merchants);
                s.AddSingleton<IPaymentRepository>(payments);
            });
        });
        using var client = factory.CreateClient();
        string url = $"/payments/{payment.PublicId}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Actor-Type", "Merchant");
        client.DefaultRequestHeaders.Add("X-Actor-Id", other.PublicId.ToString());
        client.DefaultRequestHeaders.Add("X-Demo-Key", otherKey);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "access");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(url + "/capture", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/refunds/" + Guid.NewGuid() + "/complete", null)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Actor-Id");
        client.DefaultRequestHeaders.Add("X-Actor-Id", owner.PublicId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Demo-Key");
        client.DefaultRequestHeaders.Add("X-Demo-Key", key);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(PaymentStatus.Authorized, payment.Status);
    }
}
