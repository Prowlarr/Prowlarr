using FluentAssertions;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Host;
using NzbDrone.Test.Common;

namespace NzbDrone.App.Test
{
    [TestFixture]
    public class KestrelLimitsFixture : TestBase
    {
        [Test]
        public void should_configure_max_request_line_size_for_long_download_links()
        {
            var args = new string[] { $"-data={TempFolder}" };

            using var host = Bootstrap.CreateConsoleHostBuilder(args, new StartupContext(args)).Build();

            var options = host.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

            options.Limits.MaxRequestLineSize.Should().Be(16_384);
        }
    }
}
