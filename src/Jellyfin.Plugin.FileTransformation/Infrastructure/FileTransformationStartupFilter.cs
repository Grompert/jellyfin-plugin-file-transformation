using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FileTransformation.Infrastructure
{
    public sealed class FileTransformationStartupFilter : IStartupFilter
    {
        private readonly ILogger<FileTransformationStartupFilter> m_logger;
        private readonly IServerConfigurationManager m_serverConfigurationManager;

        public FileTransformationStartupFilter(
            ILogger<FileTransformationStartupFilter> logger,
            IServerConfigurationManager serverConfigurationManager)
        {
            m_logger = logger;
            m_serverConfigurationManager = serverConfigurationManager;
        }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                m_logger.LogInformation("[FileTransformation] Installing response transformation middleware");

                string baseUrl = m_serverConfigurationManager.GetNetworkConfiguration().BaseUrl;
                app.UseMiddleware<FileTransformationMiddleware>(baseUrl);

                next(app);
            };
        }
    }
}
