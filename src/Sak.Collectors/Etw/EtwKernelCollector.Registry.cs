using System.Globalization;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Sak.Collectors.Registry;
using Sak.Core.Events;

namespace Sak.Collectors.Etw;

public sealed partial class EtwKernelCollector
{
    // Смещение видов реестра при схлопывании, чтобы не пересекаться с видами файловых операций.
    private const int RegistryKindOffset = 100;

    private readonly RegistryKeyNames _registryKeys = new();

    // Создание ключа (RegistryCreate) не собирается: ETW шлёт его и на открытие существующего
    // ключа, а признака «создан новый» в событии нет. Новые ключи видны по значениям,
    // которые в них записываются, и по снимкам «до и после» (SYS-05).
    private void SubscribeRegistry(KernelTraceEventParser kernel)
    {
        kernel.RegistryKCBCreate += data => _registryKeys.Set(data.KeyHandle, data.KeyName);
        kernel.RegistryKCBRundownBegin += data =>
        {
            _registryKeys.Set(data.KeyHandle, data.KeyName);
            Stats.RegistryKeyFromRundown();
        };
        kernel.RegistryKCBRundownEnd += data => _registryKeys.Set(data.KeyHandle, data.KeyName);

        kernel.RegistrySetValue += data => OnRegistry(data, RegistryOperation.SetValue);
        kernel.RegistryDeleteValue += data => OnRegistry(data, RegistryOperation.DeleteValue);
        kernel.RegistryDelete += data => OnRegistry(data, RegistryOperation.DeleteKey);

        // KCB удаляется уже после события удаления ключа, так что имя к нему ещё известно.
        kernel.RegistryKCBDelete += data => _registryKeys.Remove(data.KeyHandle);
    }

    private void OnRegistry(RegistryTraceData data, RegistryOperation operation)
    {
        var timestampUtc = data.TimeStamp.ToUniversalTime();
        if (data.Status != 0 || !TryResolveProcess(data.ProcessID, timestampUtc, out var process))
        {
            return;
        }

        var keyName = _registryKeys.Resolve(data.KeyHandle, data.KeyName);
        if (keyName is null)
        {
            // Блок управления ключом создан до начала наблюдения и его имя неизвестно.
            Stats.UnnamedRegistryEvent();
            keyName = string.Create(CultureInfo.InvariantCulture, $"<ключ 0x{data.KeyHandle:X}>");
        }

        var valueName = operation == RegistryOperation.DeleteKey ? null : data.ValueName;
        var target = valueName is null ? keyName : $"{keyName}\\{valueName}";
        if (!_coalescer.ShouldEmit(process, RegistryKindOffset + (int)operation, target, timestampUtc))
        {
            Stats.Coalesced();
            return;
        }

        // Схлопывание — по исходному пути: ключ контейнера и настоящий HKCU — разные ключи.
        var normalized = _registryPaths.Normalize(keyName);
        Stats.RegistryEvent();
        _sink.Publish(new RegistryEvent(timestampUtc, process, operation, normalized.Path, keyName, valueName, normalized.Container));
    }
}
