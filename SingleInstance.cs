using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace LocalAceSwitch
{
    // Both kernel objects are confined to this logon session and account.
    // The sole notification is a semaphore pulse. There is no message payload.
    internal sealed class SingleInstance : IDisposable
    {
        private readonly string scope;
        private readonly object lifecycle = new object();
        private Mutex gate;
        private Semaphore wake;
        private ManualResetEvent stop;
        private Thread listener;
        private bool attempted;
        private volatile bool disposed;

        internal SingleInstance() { scope = "Desktop"; }

        // Tests cannot accidentally signal a running copy of the application.
        internal SingleInstance(Guid testId) { scope = "Test." + testId.ToString("N"); }

        private static bool EnterGate(Mutex mutex)
        {
            try { return mutex.WaitOne(2000); }
            catch (AbandonedMutexException) { return true; }
        }

        private static bool PrivateTo(NativeObjectSecurity acl, SecurityIdentifier user)
        {
            if (!user.Equals(acl.GetOwner(typeof(SecurityIdentifier)))) return false;
            foreach (AccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !user.Equals(rule.IdentityReference))
                    return false;
            return true;
        }

        internal bool TryEnter(Action activate)
        {
            if (activate == null) throw new ArgumentNullException("activate");
            lock (lifecycle)
            {
                if (disposed) throw new ObjectDisposedException("SingleInstance");
                if (attempted) throw new InvalidOperationException("已完成启动检查。");
                attempted = true;
                bool held = false, primary = false;
                try
                {
                    SecurityIdentifier user;
                    using (var self = WindowsIdentity.GetCurrent()) user = self.User;
                    string prefix = @"Local\LocalAceSwitch." + scope + "." + user.Value;
                    var gateAcl = new MutexSecurity();
                    gateAcl.SetOwner(user);
                    gateAcl.SetAccessRuleProtection(true,false);
                    gateAcl.AddAccessRule(new MutexAccessRule(user,MutexRights.FullControl,AccessControlType.Allow));
                    var wakeAcl = new SemaphoreSecurity();
                    wakeAcl.SetOwner(user);
                    wakeAcl.SetAccessRuleProtection(true,false);
                    wakeAcl.AddAccessRule(new SemaphoreAccessRule(user,SemaphoreRights.FullControl,AccessControlType.Allow));

                    // Creating an initially owned mutex serializes first launch with
                    // publication of the listener. Keep this handle, not ownership,
                    // until shutdown, so Dispose may run on any thread.
                    bool freshGate;
                    gate = new Mutex(true,prefix + ".Gate",out freshGate,gateAcl);
                    held = freshGate;
                    if (!freshGate)
                    {
                        if (!PrivateTo(gate.GetAccessControl(),user)) return true;
                        held = EnterGate(gate);
                        if (!held) return true;
                    }
                    bool created;
                    wake = new Semaphore(0,64,prefix + ".Wake",out created,wakeAcl);
                    if (!created)
                    {
                        // A wake object without the matching gate is unrelated.
                        if (freshGate || !PrivateTo(wake.GetAccessControl(),user)) return true;
                        try { wake.Release(); }
                        catch (SemaphoreFullException) { } // Activation is already queued.
                        return false;
                    }
                    stop = new ManualResetEvent(false);
                    listener = new Thread(new ThreadStart(delegate { Listen(activate); }))
                    {
                        IsBackground = true, Name = "ACE window activation"
                    };
                    listener.Start();
                    primary = true;
                    return true;
                }
                catch (Exception)
                {
                    // A name collision, access failure or missing OS capability
                    // must not strand the user without a usable window.
                    return true;
                }
                finally
                {
                    if (!primary)
                    {
                        if (wake != null) wake.Dispose();
                        if (stop != null) stop.Dispose();
                        listener = null;
                    }
                    if (held) gate.ReleaseMutex();
                    if (!primary && gate != null) gate.Dispose();
                }
            }
        }

        private void Listen(Action activate)
        {
            var handles = new WaitHandle[] { stop, wake };
            try
            {
                while (!disposed && WaitHandle.WaitAny(handles) == 1 && !disposed)
                {
                    try { activate(); }
                    catch (Exception) { } // A closing dispatcher must not terminate the process.
                }
            }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            lock (lifecycle)
            {
                if (disposed) return;
                disposed = true;
                if (listener == null) return;
            }
            bool held = false;
            try
            {
                held = EnterGate(gate);
                stop.Set();
                if (listener != Thread.CurrentThread) listener.Join(1000);
            }
            finally
            {
                wake.Dispose();
                stop.Dispose();
                if (held) gate.ReleaseMutex();
                gate.Dispose();
            }
        }
    }
}
