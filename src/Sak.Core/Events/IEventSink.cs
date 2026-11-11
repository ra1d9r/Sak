namespace Sak.Core.Events;

/// <summary>
/// Приёмник событий от сборщиков: консольный вывод, запись в базу, передача в интерфейс.
/// </summary>
/// <remarks>
/// Вызывается из потока сборщика, поэтому реализация должна быть быстрой и не блокировать:
/// долгую работу (запись в БД, IPC) выносит в свою очередь.
/// </remarks>
public interface IEventSink
{
    void Publish(SystemEvent systemEvent);
}
