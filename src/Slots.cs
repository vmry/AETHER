using System.Threading.Channels;
namespace AETHER;

// Purely asynchronous, bounded permits. Cancelling a waiter never destroys a permit
// in use by another task. No wait handle needs disposal while callbacks are draining.
internal sealed class Slots
{
    readonly Channel<byte> slots;
    public Slots(int count)
    {
        slots = Channel.CreateBounded<byte>(count);
        for (int i = 0; i < count; ++i) Release();
    }
    public ValueTask<byte> WaitAsync(CancellationToken ct) => slots.Reader.ReadAsync(ct);
    public void Release()
    {
        if (!slots.Writer.TryWrite(0)) throw new InvalidOperationException("Unbalanced permit");
    }
}
