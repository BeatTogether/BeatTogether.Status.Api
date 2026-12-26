using BeatTogether.Status.Api.Controllers.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net.Http.Json;
using System.Text.Json;

namespace BeatTogether.Status.Api.Controllers.Services
{
    public interface IServerAvailability
    {
        bool IsOnline { get; }
    }

    public sealed class NodeStatusMonitor : BackgroundService, IServerAvailability
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IOptionsMonitor<StatusConfiguration> _configuration;
        private readonly ILogger<NodeStatusMonitor> _logger;
        private bool _isOnline = true;

        public NodeStatusMonitor(
            IHttpClientFactory httpClientFactory,
            IOptionsMonitor<StatusConfiguration> configuration,
            ILogger<NodeStatusMonitor> logger)
        {
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _logger = logger;
        }

        public bool IsOnline => _isOnline;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                _isOnline = await CheckServerAvailability(stoppingToken);

                try
                {
                    await Task.Delay(
                        TimeSpan.FromSeconds(Math.Max(1, _configuration.CurrentValue.NodeStatusCheckIntervalSeconds)),
                        stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        private async Task<bool> CheckServerAvailability(CancellationToken stoppingToken)
        {
            var configuration = _configuration.CurrentValue;
            var attempts = 1 + Math.Max(0, configuration.NodeStatusCheckRetries);
            var httpClient = _httpClientFactory.CreateClient();
            httpClient.Timeout = TimeSpan.FromSeconds(Math.Max(1, configuration.NodeStatusCheckTimeoutSeconds));

            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                try
                {
                    using var response = await httpClient.GetAsync(configuration.NodeStatusCheckUrl, stoppingToken);
                    response.EnsureSuccessStatusCode();
                    var nodes = await response.Content.ReadFromJsonAsync<List<NodeStatus>>(cancellationToken: stoppingToken);

                    if (nodes is not null && nodes.Count > 0 && nodes.All(node => !node.Online))
                    {
                        _logger.LogWarning("The server is offline because all nodes reported offline by {NodeStatusCheckUrl}.", configuration.NodeStatusCheckUrl);
                        return false;
                    }

                    return nodes is not null;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return false;
                }
                catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
                {
                    if (attempt == attempts)
                    {
                        _logger.LogWarning(exception, "The server is offline because the node status endpoint {NodeStatusCheckUrl} was unreachable after {Attempts} attempts.", configuration.NodeStatusCheckUrl, attempts);
                        return false;
                    }
                }
            }

            return false;
        }

        private sealed class NodeStatus
        {
            public bool Online { get; set; }
        }
    }
}
