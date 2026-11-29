using CatClawMusic.Core.Abstractions;
using Microsoft.UI.Dispatching;

namespace CatClawMusic.WinUI.Services;

/// <summary>把 DispatcherQueue 包成 Core 层可用的接口，ViewModel 不引用 Microsoft.UI。</summary>
public sealed class UiDispatcher : IUiDispatcher
{
    private readonly DispatcherQueue _queue;

    public UiDispatcher()
    {
        _queue = DispatcherQueue.GetForCurrentThread()
                 ?? throw new InvalidOperationException("UiDispatcher 必须在 UI 线程构造");
    }

    public bool HasThreadAccess => _queue.HasThreadAccess;

    public void Post(Action action)
    {
        if (_queue.HasThreadAccess) action();
        else _queue.TryEnqueue(() => action());
    }
}
