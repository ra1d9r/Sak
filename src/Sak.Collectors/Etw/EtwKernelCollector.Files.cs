using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Sak.Collectors.Files;
using Sak.Core.Events;
using Sak.Core.Processes;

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

        // Событие имени с тем же FileKey приходит и после переименования — с новым путём,
        // и после записи, у которой имени ещё не было (D-011).
        kernel.FileIOFileCreate += data => OnFileName(data, isNewName: true);
        kernel.FileIOName += data => OnFileName(data, isNewName: false);
        kernel.FileIOFileRundown += data => OnFileName(data, isNewName: false);
    }

    private void OnFileName(FileIONameTraceData data, bool isNewName)
    {
        var timestampUtc = data.TimeStamp.ToUniversalTime();
        if (isNewName)
        {
            _renames.OnName(data.FileKey, data.FileName, timestampUtc, _resolvedRenames);
            EmitRenames();
        }

        _unnamedWrites.OnName(data.FileKey, data.FileName, timestampUtc, _namedWrites, _expiredWrites);
        EmitWaitingWrites();
    }

    /// <summary>
    /// Передаёт записи, для которых пришло имя, и считает записями без имени те,
    /// что его не дождались.
    /// </summary>
    private void EmitWaitingWrites()
    {
        foreach (var (write, rawPath) in _namedWrites)
        {
            Stats.UnnamedFileEventResolved();
            if (FileSystemPathFilter.IsFileSystemPath(rawPath))
            {
                EmitFile(write.TimestampUtc, write.Process, FileOperation.Write, rawPath);
            }
        }

        foreach (var write in _expiredWrites)
        {
            CountUnnamedWrite(write.Pid);
        }

        _namedWrites.Clear();
        _expiredWrites.Clear();
    }

    private void CountUnnamedWrite(int pid)
    {
        Stats.UnnamedFileEvent();
        UnnamedFileWrite?.Invoke(pid);
    }

    /// <summary>Передаёт переименования, для которых пришло новое имя или истекло ожидание.</summary>
    private void EmitRenames()
    {
        if (_resolvedRenames.Count == 0)
        {
            return;
        }

        foreach (var (rename, newRawPath) in _resolvedRenames)
        {
            var newPath = newRawPath is not null && FileSystemPathFilter.IsFileSystemPath(newRawPath) ? newRawPath : null;
            EmitFile(rename.TimestampUtc, rename.Process, FileOperation.Rename, rename.RawPath, rename.IsDirectory, newPath);
        }

        _resolvedRenames.Clear();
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

        _pendingFiles.Add(data.IrpPtr, new PendingFileOperation(kind, process, path, timestampUtc, FileKey: data.FileKey), timestampUtc);
    }

    private void OnFileOperationEnd(FileIOOpEndTraceData data)
    {
        if (!_pendingFiles.TryComplete(data.IrpPtr, out var pending) || data.NtStatus != 0)
        {
            return;
        }

        if (pending.Kind == PendingFileOperationKind.Rename)
        {
            // Новое имя приходит отдельным событием — переименование ждёт его (RenameTargets).
            _renames.OnRename(pending.FileKey, new PendingRename(pending.Process, pending.Path, pending.TimestampUtc, pending.IsDirectory), _resolvedRenames);
            EmitRenames();
            return;
        }

        var operation = pending.Kind switch
        {
            PendingFileOperationKind.Create => PendingFileOperations.ResolveCreateResult(data.ExtraInfo),
            PendingFileOperationKind.Delete => FileOperation.Delete,
            _ => (FileOperation?)null,
        };

        if (operation is { } op)
        {
            EmitFile(pending.TimestampUtc, pending.Process, op, pending.Path, pending.IsDirectory);
        }
    }

    private void OnFileWrite(FileIOReadWriteTraceData data)
    {
        var path = data.FileName;
        var timestampUtc = data.TimeStamp.ToUniversalTime();
        if (string.IsNullOrEmpty(path))
        {
            // Имя для FileKey может прийти позже — запись ждёт его (UnnamedWrites).
            if (!TryResolveProcess(data.ProcessID, timestampUtc, out var writer))
            {
                return;
            }

            if (!_unnamedWrites.Add(data.FileKey, new PendingWrite(writer, data.ProcessID, timestampUtc), _expiredWrites))
            {
                CountUnnamedWrite(data.ProcessID);
            }

            EmitWaitingWrites();
            return;
        }

        if (!FileSystemPathFilter.IsFileSystemPath(path) || !TryResolveProcess(data.ProcessID, timestampUtc, out var process))
        {
            return;
        }

        EmitFile(timestampUtc, process, FileOperation.Write, path);
    }

    /// <summary>
    /// Схлопывает повторы и передаёт событие с нормализованным путём. Повторы отсекаются
    /// по исходному пути, до нормализации: записей в один файл бывают тысячи, а раскрытие
    /// имени 8.3 обращается к файловой системе.
    /// </summary>
    private void EmitFile(DateTime timestampUtc, ProcessKey process, FileOperation operation, string rawPath, bool isDirectory = false, string? newRawPath = null)
    {
        if (!_coalescer.ShouldEmit(process, (int)operation, rawPath, timestampUtc))
        {
            Stats.Coalesced();
            return;
        }

        if (!_filePaths.TryNormalize(rawPath, out var path))
        {
            Stats.UnnormalizedPath();
        }

        if (_own.IsOwnFileFlush(process, path))
        {
            Stats.OwnFileFlush();
            return;
        }

        string? newPath = null;
        if (newRawPath is not null)
        {
            if (!_filePaths.TryNormalize(newRawPath, out newPath))
            {
                Stats.UnnormalizedPath();
            }

            Stats.RenameWithNewName();
        }
        else if (operation == FileOperation.Rename)
        {
            Stats.RenameWithoutNewName();
        }

        Stats.FileEvent();
        _sink.Publish(new FileEvent(timestampUtc, process, operation, path, rawPath, newPath, isDirectory));
    }
}
