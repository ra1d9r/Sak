using Sak.Service;

var builder = Host.CreateApplicationBuilder(args);

// При запуске из консоли работает как обычный процесс, под SCM — как служба Windows.
builder.Services.AddWindowsService(options => options.ServiceName = "Sak");
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
