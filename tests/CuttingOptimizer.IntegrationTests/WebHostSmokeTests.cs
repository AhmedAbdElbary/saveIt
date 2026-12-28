using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CuttingOptimizer.IntegrationTests;

public class WebHostSmokeTests
{
    [Fact]
    public async Task Web_host_serves_the_application_shell()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
