using System;
using System.Threading.Tasks;

namespace pyToneRIP.Shared
{
    internal static class PreviewApprovalGate
    {
        // UI lifetime and the user's durable approval are separate. After
        // approval, cancellation still comes from the explicit cancel marker
        // or the Windows workflow/spooler monitor, not UI completion alone.
        public static async Task ObserveClosureAsync(Task closed, Func<bool> approved, Action cancel, Action<Exception> reportFailure)
        {
            try { await closed; }
            catch (Exception error) { reportFailure(error); }
            if (!approved()) cancel();
        }

        public static async Task WaitAsync(Func<bool> approved, Func<bool> canceled, Task uiClosed, Func<Task> poll = null)
        {
            while (true)
            {
                if (canceled()) throw new OperationCanceledException("Print preview was canceled.");
                if (poll != null) await poll();
                if (canceled()) throw new OperationCanceledException("Print preview was canceled.");
                if (approved()) return;
                if (uiClosed.IsCompleted)
                {
                    await uiClosed;
                    throw new OperationCanceledException("Print preview closed before approval.");
                }
                await Task.WhenAny(uiClosed, Task.Delay(100));
            }
        }
    }
}
