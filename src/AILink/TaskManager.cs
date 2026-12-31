using System;
using System.Collections.Generic;
using System.Linq;

namespace AILink
{
    public class TaskRuntime
    {
        public TaskRecord Record;
        public RouteTarget Target;
        public System.Threading.CancellationTokenSource Cts = new System.Threading.CancellationTokenSource();
        public string Pass = "";
        public int EphemeralPort = 0;
        public volatile bool CancelRequested = false;
        public long ExpiresAt = 0;
    }

    public class TaskManager
    {
        public static TaskManager Instance { get; } = new TaskManager();
        private readonly Dictionary<string, TaskRuntime> _active = new Dictionary<string, TaskRuntime>();
        private readonly object _gate = new object();
        public event Action Changed;

        public TaskRuntime Create(TaskRecord rec, RouteTarget target)
        {
            rec.Id = "t_" + Json.RandomHex(5);
            rec.CreatedAt = Json.NowMs();
            rec.State = "pending";
            if (target != null)
            {
                if (target.Kind == "node") rec.NodeId = target.NodeId;
                else if (target.Kind == "proxy") rec.NodeId = target.ProxyId;
                else rec.NodeId = "direct";
            }
            var rt = new TaskRuntime { Record = rec, Target = target ?? new RouteTarget { Kind = "direct" }, Pass = Json.RandomHex(12) };
            lock (_gate) { _active[rec.Id] = rt; }
            ConfigStore.Config.Tasks.Add(rec);
            if (ConfigStore.Config.Tasks.Count > 300)
                ConfigStore.Config.Tasks.RemoveRange(0, ConfigStore.Config.Tasks.Count - 300);
            var h = Changed; if (h != null) h();
            return rt;
        }

        public TaskRuntime FindByCreds(string user, string pass)
        {
            lock (_gate)
            {
                TaskRuntime rt;
                if (user != null && _active.TryGetValue(user, out rt) && rt.Pass == pass)
                {
                    if (rt.ExpiresAt > 0 && rt.ExpiresAt <= Json.NowMs()) return null;
                    return rt;
                }
                return null;
            }
        }

        public TaskRuntime Find(string id)
        {
            lock (_gate) { TaskRuntime rt; return id != null && _active.TryGetValue(id, out rt) ? rt : null; }
        }

        public List<TaskRuntime> Active()
        {
            lock (_gate) return _active.Values.ToList();
        }

        public void Finish(TaskRuntime rt, string state, string error)
        {
            if (rt == null) return;
            rt.Record.State = state;
            rt.Record.Error = error ?? "";
            rt.Record.FinishedAt = Json.NowMs();
            if (rt.EphemeralPort > 0) { LocalGateway.Instance.CloseEphemeral(rt.EphemeralPort); rt.EphemeralPort = 0; }
            lock (_gate) { _active.Remove(rt.Record.Id); }
            ConfigStore.Log("task", rt.Record.Kind + " " + rt.Record.State + (string.IsNullOrEmpty(error) ? "" : ": " + error), state == "done" ? "info" : "warn");
            try { ConfigStore.Save(); } catch { }
            var h = Changed; if (h != null) h();
        }

        public void OnUpstreamFailure(TaskRuntime rt, string error)
        {
            if (rt == null) return;
            if (rt.Record != null && rt.Record.Kind == "gateway") { rt.Record.Error = error; return; }
            if (rt.Record.Protected && !rt.Record.FixedEgress && !SafeMode.IsBlocked(rt.Record.Id, rt.Record.NodeId))
            {
                SafeMode.Trigger("任务 " + rt.Record.Id + " 线路中断: " + error, rt.Record.Id, rt.Record.NodeId);
            }
            rt.Record.Error = error;
        }

        public void Cancel(string taskId)
        {
            var rt = Find(taskId);
            if (rt == null) return;
            rt.CancelRequested = true;
            try { rt.Cts.Cancel(); } catch { }
        }
    }
}
