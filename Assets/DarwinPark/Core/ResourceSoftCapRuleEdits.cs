using System.Globalization;
using System.IO;

namespace DarwinPark.Core
{
    // ★ 新增：只保存资源软上限规则字段，保留外部注释、其他规则和未知字段。
    public static class ResourceSoftCapRuleEdits
    {
        public static string Edit(string text, bool enabled, int softCap)
        {
            if (softCap < 1 || softCap > 100000)
                throw new InvalidDataException("资源软上限须为1到100000");
            text = MutationRuleEdits.Set(text, "resourceSoftCapEnabled", enabled ? "true" : "false");
            text = MutationRuleEdits.Set(text, "resourceSoftCap", softCap.ToString(CultureInfo.InvariantCulture));
            GameplayTuning.Parse(text);
            return text;
        }
    }
}
