using Sak.Service;

if (args is ["install", ..] or ["uninstall", ..])
{
    return ServiceInstaller.Run(args);
}

var builder = Host.CreateApplicationBuilder(args);

// При запуске из консоли работает как обычный процесс, под SCM — как служба Windows.
builder.Services.AddWindowsService(options => options.ServiceName = Sak.Core.Ipc.ServiceProtocol.ServiceName);
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
return 0;
