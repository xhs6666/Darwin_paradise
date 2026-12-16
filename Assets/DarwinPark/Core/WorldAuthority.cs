using System;
using UnityEngine;

namespace DarwinPark.Core
{
    // ★ 新增：底层只认识模拟/编辑权限，不反向引用网络UI；客户端只展示服务端状态，不运行第二份生态。
    public enum WorldGameMode { Free = 0, Survival = 1 }

    public static class WorldAuthority
    {
        public static bool Online,IsReplica,RtsMode,RemoteCommand;
        public static bool CanEdit=true;
        // ★ 新增：区分自由模式与生存模式；生存模式下关闭沙盒编辑、放置与加基因功能，仅保留时间与操控。
        public static WorldGameMode GameMode=WorldGameMode.Free;
        // ★ 新增：生存模式作弊开关（点击 FPS 区域 7 次切换），开启后解锁全部自由模式功能。
        public static bool SurvivalCheatMode;
        public static event Action SurvivalCheatChanged;
        public static bool IsSurvival=>GameMode==WorldGameMode.Survival;
        public static bool CanSandboxEdit=>CanEdit&&(!IsSurvival||SurvivalCheatMode);
        public static void SetSurvivalCheat(bool enabled)
        {
            if(SurvivalCheatMode==enabled)return;
            SurvivalCheatMode=enabled;
            SurvivalCheatChanged?.Invoke();
        }
        public static Func<bool,float,bool> RequestTime;
        public static bool InterceptTime(bool running,float scale)
        {
            if(!Online)return false;
            if(!CanEdit)return true;
            if(IsReplica){RequestTime?.Invoke(running,scale);return true;}return false;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset(){Online=IsReplica=RtsMode=RemoteCommand=SurvivalCheatMode=false;CanEdit=true;GameMode=WorldGameMode.Free;RequestTime=null;SurvivalCheatChanged=null;}
    }
}
