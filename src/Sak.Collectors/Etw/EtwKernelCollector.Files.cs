using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Sak.Collectors.Files;
using Sak.Core.Events;

namespace Sak.Collectors.Etw;

public sealed partial class EtwKernelCollector
{
    // CreateOptions. TraceEvent называет эти биты иначе, поэтому сравниваем числа.
    private const long FileDirectoryFile = 0x1;
    private const long FileDeleteOnClose = 0x1000;

    // CreateDisposition: FILE_OPEN — открыть только существующий; такое открытие ничего не создаёт.
    private const int FileOpen = 1;

    // FILE_INFORMATION_CLASS для SetInformationFile. Современный DeleteFile/MoveFile
    // используют Ex-варианты, и ETW пишет их в событие SetInfo, а не Delete/Rename.
    private const int FileRenameInformation = 10;
    private const int FileDispositionInformation = 13;
    private const int FileDispositionInformationEx = 64;
    private const int FileRenameInformationEx = 65;

    private void SubscribeFiles(KernelTraceEventParser kernel)
    {
        kernel.FileIOCreate += OnFileCreate;
        kernel.FileIOWrite += OnFileWrite;
        kernel.FileIODelete += data => OnFileInfo(data, PendingFileOperationKind.Delete);
        kernel.FileIORename += data => OnFileInfo(data, PendingFileOperationKind.Rename);
        kernel.FileIOSetInfo += OnFileSetInfo;
        kernel.FileIOOperationEnd += OnFileOperationEnd;
    }

    private void OnFileCreate(FileIOCreateTraceData data)
    {
        var options = (long)data.CreateOptions;
        var deleteOnClose = (options & FileDeleteOnClose) != 0;
        if ((int)data.CreateDisposition == FileOpen && !deleteOnClose)
        {
            return;
        }

        var path = data.FileName;
        var timestampUtc = data.TimeStamp.ToUniversalTime();
        if (!FileSystemPathFilter.IsFileSystemPath(path) || !TryResolveProcess(data.ProcessID, timestampUtc, out var process))
        {
            return;
        }

        // Файл, открытый с FILE_DELETE_ON_CLOSE, будет удалён при закрытии — учитываем как удаление.
        var kind = deleteOnClose && (int)data.CreateDisposition == FileOpen
            ? PendingFileOperationKind.Delete
            : PendingFileOperationKind.Create;
        var isDirectory = (options & FileDirectoryFile) != 0;
        _pendingFiles.Add(
            data.IrpPtr,
            new PendingFileOperation(kind, process, path, timestampUtc, isDirectory),
            timestampUtc);
    }

    private void OnFileSetInfo(FileIOInfoTraceData data)
    {
        var kind = data.InfoClass switch
        {
            FileDispositionInformation or FileDispositionInformationEx => PendingFileOperationKind.Delete,
            FileRenameInformation or FileRenameInformationEx => PendingFileOperationKind.Rename,
            _ => (PendingFileOperationKind?)null,
        };

        if (kind is { } k)
        {
            OnFileInfo(data, k);
        }
    }

    private void OnFileInfo(FileIOInfoTraceData data, PendingFileOperationKind kind)
    {
        var path = data.FileName;
        var timestampUtc = data.TimeStamp.ToUniversalTime();
        if (!FileSystemPathFilter.IsFileSystemPath(path) || !TryResolveProcess(data.ProcessID, timestampUtc, out var process))
        {
            return;
        }

        _pendingFiles.Add(data.IrpPtr, new PendingFileOperation(kind, process, path, timestampUtc), timestampUtc);
    }

    private void OnFileOperationEnd(FileIOOpEndTraceData data)
    {
        if (!_pendingFiles.TryComplete(data.IrpPtr, out var pending) || data.NtStatus != 0)
        {
            return;
        }

        var operation = pending.Kind switch
        {
            PendingFileOperationKind.Create => PendingFileOperations.ResolveCreateResult(data.ExtraInfo),
            PendingFileOperationKind.Delete => FileOperation.Delete,
            PendingFileOperationKind.Rename => FileOperation.Rename,
            _ => (FileOperation?)null,
        };

        if (operation is { } op)
        {
            EmitFile(new FileEvent(pending.TimestampUtc, pending.Process, op, pending.Path, pending.Path, IsDirectory: pending.IsDirectory));
        }
    }

    private void OnFileWrite(FileIOReadWriteTraceData data)
    {
        var path = data.FileName;
        if (!FileSystemPathFilter.IsFileSystemPath(path))
        {
            if (string.IsNullOrEmpty(path))
            {
                Stats.UnnamedFileEvent();
            }

            return;
        }

        var timestampUtc = data.TimeStamp.ToUniversalTime();
        if (!TryResolveProcess(data.ProcessID, timestampUtc, out var process))
        {
            return;
        }

        EmitFile(new FileEvent(timestampUtc, process, FileOperation.Write, path, path));
    }

    private void EmitFile(FileEvent fileEvent)
    {
        if (!_coalescer.ShouldEmit(fileEvent.Process, (int)fileEvent.Operation, fileEvent.Path, fileEvent.TimestampUtc))
        {
            Stats.Coalesced();
            return;
        }

        Stats.FileEvent();
        _sink.Publish(fileEvent);
    }
}
