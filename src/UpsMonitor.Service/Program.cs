using UpsMonitor.Core;
using UpsMonitor.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = AppPaths.ServiceName);
builder.Services.AddHostedService<MonitorHostService>();
builder.Build().Run();
