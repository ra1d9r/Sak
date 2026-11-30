using System.Text.Encodings.Web;
using System.Text.Json;
using Sak.Core.Events;
using Sak.Core.Processes;

namespace Sak.Cli.Probe;

/// <summary>
/// Пишет поток событий в файл JSON Lines (<c>sak probe --out</c>): одна строка — одно событие.
/// Вызывается из потока сборщика.
/// </summary>
internal sealed class JsonlEventSink : IProbeOutput, IDisposable
{
    private static readonly byte[] NewLine = "\n"u8.ToArray();

    private readonly FileStream _stream;
    private readonly Utf8JsonWriter _writer;
    private readonly ProcessTree _tree;

    public JsonlEventSink(string path, ProcessTree tree)
    {
        _tree = tree;
        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 64 * 1024);
        _writer = new Utf8JsonWriter(_stream, new JsonWriterOptions
        {
            // Кириллица и пути без экранирования \uXXXX: файл читает человек.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    public long Written { get; private set; }

    public void Write(SystemEvent systemEvent, ProcessTreeNode? node, int depth)
    {
        var w = _writer;
        w.WriteStartObject();
        w.WriteString("time", systemEvent.TimestampUtc);
        w.WriteString("type", TypeName(systemEvent));
        w.WriteNumber("pid", systemEvent.Process.Pid);
        w.WriteString("process", systemEvent.Process.ToString());
        if ((node?.Instance.ImageName) is { } image)
        {
            w.WriteString("image", image);
        }

        w.WriteNumber("depth", depth);

        switch (systemEvent)
        {
            case ProcessStartedEvent started:
                WriteStart(w, started, node);
                break;

            case ProcessStoppedEvent stopped:
                WriteNullable(w, "exitCode", stopped.Instance.ExitCode);
                break;

            case FileEvent file:
                w.WriteString("op", file.Operation.ToString().ToLowerInvariant());
                w.WriteString("path", file.Path);
                w.WriteString("rawPath", file.RawPath);
                if (file.NewPath is not null)
                {
                    w.WriteString("newPath", file.NewPath);
                }

                w.WriteBoolean("isDirectory", file.IsDirectory);
                break;

            case RegistryEvent registry:
                w.WriteString("op", registry.Operation.ToString().ToLowerInvariant());
                w.WriteString("key", registry.KeyPath);
                w.WriteString("rawKey", registry.RawKeyPath);
                if (registry.ValueName is not null)
                {
                    w.WriteString("value", registry.ValueName);
                }

                if (registry.Container is not null)
                {
                    w.WriteString("container", registry.Container);
                }

                break;
        }

        w.WriteEndObject();
        w.Flush();
        w.Reset();
        _stream.Write(NewLine);
        Written++;
    }

    public void Dispose()
    {
        _writer.Dispose();
        _stream.Dispose();
    }

    private void WriteStart(Utf8JsonWriter w, ProcessStartedEvent started, ProcessTreeNode? node)
    {
        var instance = started.Instance;
        w.WriteString("path", instance.ImagePath);
        w.WriteString("commandLine", instance.CommandLine);
        WriteNullable(w, "parentPid", instance.ParentPid);
        var parentKey = node?.Parent?.Key ?? instance.ParentKey;
        if (parentKey is { } key)
        {
            w.WriteString("parent", key.ToString());
            if (_tree.TryGet(key, out var parent) && parent.Instance.ImageName is { } parentImage)
            {
                w.WriteString("parentImage", parentImage);
            }
        }

        w.WriteBoolean("parentUnknown", node?.ParentUnknown ?? instance.ParentKey is null);
        w.WriteBoolean("alreadyRunning", started.AlreadyRunning);
    }

    private static void WriteNullable(Utf8JsonWriter w, string name, int? value)
    {
        if (value is { } v)
        {
            w.WriteNumber(name, v);
        }
        else
        {
            w.WriteNull(name);
        }
    }

    private static string TypeName(SystemEvent systemEvent) => systemEvent switch
    {
        ProcessStartedEvent => "process_start",
        ProcessStoppedEvent => "process_stop",
        FileEvent => "file",
        RegistryEvent => "registry",
        _ => "other",
    };
}
