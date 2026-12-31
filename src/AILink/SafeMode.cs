using System;
using System.Collections.Generic;
using System.Linq;

namespace AILink
{
    /// <summary>Safe mode: protection, lock state machine. Hard constraints live here.</summary>
    public static class SafeMode
    {
        public static event Action Changed;

        public static bool IsProtected(string function)
        {
            var s = ConfigStore.Config.Safe;
            string ov;
            if (s.FunctionOverride != null && s.FunctionOverride.TryGetValue(function ?? "", out ov))
            {
                if (ov == "on") return true;
                if (ov == "off") return false;
            }
            return s.GlobalEnabled;
        }

        public static bool IsBlocked(string taskId, string nodeId)
        {
            var s = ConfigStore.Config.Safe;
            if (s.EmergencyBlocked) return true;
            if (s.BlockAll) return true;
            if (!string.IsNullOrEmpty(taskId) && s.BlockedTasks.Contains(taskId)) return true;
            if (!string.IsNullOrEmpty(nodeId) && s.BlockedNodes.Contains(nodeId)) return true;
            return false;
        }

        public static bool IsGloballyBlocked
        {
            get { var s = ConfigStore.Config.Safe; return s.EmergencyBlocked || s.BlockAll; }
        }

        public static void Trigger(string reason, string taskId, string nodeId)
        {
            var s = ConfigStore.Config.Safe;
            bool changed = false;
            if (!s.Locked) { s.Locked = true; s.LockedAt = Json.NowMs(); s.LockReason = reason; changed = true; }
            switch (s.BlockScope)
            {
                case "task":
                    if (!string.IsNullOrEmpty(taskId) && !s.BlockedTasks.Contains(taskId)) { s.BlockedTasks.Add(taskId); changed = true; }
                    break;
                case "line":
                    if (!string.IsNullOrEmpty(nodeId) && !s.BlockedNodes.Contains(nodeId)) { s.BlockedNodes.Add(nodeId); changed = true; }
                    else if (!string.IsNullOrEmpty(taskId) && !s.BlockedTasks.Contains(taskId)) { s.BlockedTasks.Add(taskId); changed = true; }
                    break;
                default:
                    if (!s.BlockAll) { s.BlockAll = true; changed = true; }
                    break;
            }
            if (changed)
            {
                ConfigStore.Log("safe", "进入安全封锁: " + reason, "warn");
                ConfigStore.Save();
                var h = Changed; if (h != null) h();
            }
        }

        public static void EmergencyBlock()
        {
            var s = ConfigStore.Config.Safe;
            s.EmergencyBlocked = true;
            s.Locked = true;
            s.LockedAt = Json.NowMs();
            s.LockReason = "用户点击紧急封锁网络";
            ConfigStore.Log("safe", "紧急封锁网络：全部专线任务禁止对外通信", "warn");
            ConfigStore.Save();
            var h = Changed; if (h != null) h();
        }

        /// <summary>Only called from the GUI after explicit user confirmation.</summary>
        public static void Unlock()
        {
            var s = ConfigStore.Config.Safe;
            s.Locked = false;
            s.BlockAll = false;
            s.EmergencyBlocked = false;
            s.BlockedNodes.Clear();
            s.BlockedTasks.Clear();
            s.LockReason = "";
            s.LockedAt = 0;
            ConfigStore.Log("safe", "用户手动解除封锁；任务不会自动续跑", "info");
            ConfigStore.Save();
            var h = Changed; if (h != null) h();
        }

        public static void SetGlobal(bool on)
        {
            ConfigStore.Config.Safe.GlobalEnabled = on;
            ConfigStore.Log("safe", on ? "安全模式总开关：开启" : "安全模式总开关：关闭", "info");
            ConfigStore.Save();
            var h = Changed; if (h != null) h();
        }

        public static string Summary()
        {
            var s = ConfigStore.Config.Safe;
            if (s.EmergencyBlocked) return "紧急封锁中";
            if (s.BlockAll) return "全局封锁中";
            if (s.Locked) return "线路封锁中";
            return s.GlobalEnabled ? "安全模式已开启" : "安全模式已关闭";
        }
    }
}
