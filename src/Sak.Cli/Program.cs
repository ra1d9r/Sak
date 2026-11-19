using System.CommandLine;
using System.Text;
using Sak.Cli.Probe;
using Sak.Cli.Service;

namespace Sak.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var root = new RootCommand("Sak — мониторинг активности программ Windows");

        root.Subcommands.Add(ProbeCommand.Create());
        root.Subcommands.Add(ServiceCommands.CreateService());
        root.Subcommands.Add(ServiceCommands.CreateMonitor());
        root.Subcommands.Add(NotImplemented("run", "Запустить программу в сессии наблюдения"));
        root.Subcommands.Add(NotImplemented("sessions", "Список сессий"));
        root.Subcommands.Add(NotImplemented("report", "Отчёт по сессии"));
        root.Subcommands.Add(NotImplemented("rollback", "Откат изменений сессии"));
        root.Subcommands.Add(NotImplemented("who", "Какая программа создала файл или папку"));

        return root.Parse(args).Invoke();
    }

    private static Command NotImplemented(string name, string description)
    {
        var command = new Command(name, description);
        command.SetAction(_ =>
        {
            Console.Error.WriteLine($"Команда «{name}» пока не реализована.");
            return 2;
        });
        return command;
    }
}
