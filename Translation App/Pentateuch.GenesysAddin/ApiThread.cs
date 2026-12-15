using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Forms;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// The one thread every call into GENESYS is made on: the thread GENESYS ran
    /// the script on. Nothing is known about whether the Client API objects a
    /// script is handed may be used from other threads, so the panel never does,
    /// requests arriving over the pipe, and the panel's own lookups, are all
    /// carried here.
    /// </summary>
    public abstract class ApiThread
    {
        public abstract void Invoke(Action action);

        public T Invoke<T>(Func<T> function)
        {
            var result = default(T);
            Invoke(() => { result = function(); });
            return result;
        }
    }

    /// <summary>
    /// When the script runs on GENESYS's UI thread: the panel is shown modally on
    /// that same thread, and calls are marshalled to it through the panel's message
    /// loop.
    /// </summary>
    public sealed class ControlApiThread : ApiThread
    {
        private readonly Control owner;

        public ControlApiThread(Control owner)
        {
            this.owner = owner;
        }

        public override void Invoke(Action action)
        {
            if (!owner.InvokeRequired)
            {
                action();
                return;
            }
            Exception failure = null;
            owner.Invoke((MethodInvoker)(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            }));
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>
    /// When the script runs on a thread with no message loop: the panel gets a
    /// thread of its own, and the script's thread waits in Pump, doing the calls
    /// handed to it, until the panel closes.
    /// </summary>
    public sealed class QueueApiThread : ApiThread
    {
        private sealed class Work
        {
            public Action Action;
            public Exception Failure;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
        }

        private readonly BlockingCollection<Work> queue = new BlockingCollection<Work>();
        private int pumpThreadId = -1;

        public override void Invoke(Action action)
        {
            if (Thread.CurrentThread.ManagedThreadId == pumpThreadId)
            {
                action();
                return;
            }
            var work = new Work { Action = action };
            try
            {
                queue.Add(work);
            }
            catch (InvalidOperationException)
            {
                throw new ObjectDisposedException("the GENESYS thread is no longer taking calls");
            }
            work.Done.Wait();
            if (work.Failure != null) ExceptionDispatchInfo.Capture(work.Failure).Throw();
        }

        /// <summary>
        /// Does the calls handed in until Stop. Call on the script's own thread.
        /// </summary>
        public void Pump()
        {
            pumpThreadId = Thread.CurrentThread.ManagedThreadId;
            foreach (var work in queue.GetConsumingEnumerable())
            {
                try { work.Action(); }
                catch (Exception ex) { work.Failure = ex; }
                work.Done.Set();
            }
        }

        public void Stop()
        {
            queue.CompleteAdding();
        }
    }
}
