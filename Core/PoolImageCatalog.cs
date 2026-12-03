namespace EsportsDirector.Core;

/// <summary>
/// 内置默认池的图片目录（1.0.17）：**名字 → 相对数据目录的路径**。
///
/// <para>这份表由 <c>artifacts\wiki-fetch\manifest.tsv</c> 生成，只收录**真的下载成功**的图片；
/// 抓取失败的条目这里没有键，<see cref="GamePools.CreateDefault"/> 就把 <see cref="GamePoolItem.ImagePath"/>
/// 留空（= 缺图占位），绝不编造路径。当前清单：**求生 53 / 监管 36 / 地图 9**。
/// 其中求生「神童 / 默剧艺人」与监管「心兽 / 牙医」是后来按 dwrg.wiki 分类差集补抓的 4 张
/// （页面正文的阵营模板与分类一致，见 <c>artifacts\wiki-fetch\name-diff.txt</c>）。</para>
///
/// <para>图片由一次性脚本从 dwrg.wiki（第五人格 BWIKI）抓取（程序运行时**不联网**），
/// 落点见 <see cref="AppPaths.ImageDirectory"/>。</para>
/// </summary>
internal static class PoolImageCatalog
{
    /// <summary>求生者：名字 → 相对路径（抓取失败的没有键）。</summary>
    private static readonly Dictionary<string, string> Survivors = new(StringComparer.Ordinal)
    {
        ["调香师"] = @"images\characters\survivors\tiaoxiangshi.png",
        ["画家"] = @"images\characters\survivors\huajia.png",
        ["记者"] = @"images\characters\survivors\jizhe.png",
        ["昆虫学者"] = @"images\characters\survivors\kunchongxuezhe.png",
        ["魔术师"] = @"images\characters\survivors\moshushi.png",
        ["前锋"] = @"images\characters\survivors\qianfeng.png",
        ["舞女"] = @"images\characters\survivors\wunv.png",
        ["幸运儿"] = @"images\characters\survivors\xingyuner.png",
        ["园丁"] = @"images\characters\survivors\yuanding.png",
        ["病患"] = @"images\characters\survivors\binghuan.png",
        ["法罗女士"] = @"images\characters\survivors\faluonvshi.png",
        ["火灾调查员"] = @"images\characters\survivors\huozai-diaochayuan.png",
        ["教授"] = @"images\characters\survivors\jiaoshou.png",
        ["拉拉队员"] = @"images\characters\survivors\laladuiyuan.png",
        ["木偶师"] = @"images\characters\survivors\muoushi.png",
        ["囚徒"] = @"images\characters\survivors\qiutu.png",
        ["先知"] = @"images\characters\survivors\xianzhi.png",
        ["野人"] = @"images\characters\survivors\yeren.png",
        ["杂技演员"] = @"images\characters\survivors\zajiyanyuan.png",
        ["慈善家"] = @"images\characters\survivors\cishanjia.png",
        ["飞行家"] = @"images\characters\survivors\feixingjia.png",
        ["击球手"] = @"images\characters\survivors\jiqiushou.png",
        ["勘探员"] = @"images\characters\survivors\kantanyuan.png",
        ["律师"] = @"images\characters\survivors\lvshi.png",
        ["牛仔"] = @"images\characters\survivors\niuzai.png",
        ["入殓师"] = @"images\characters\survivors\rulianshi.png",
        ["小女孩"] = @"images\characters\survivors\xiaonvhai.png",
        ["医生"] = @"images\characters\survivors\yisheng.png",
        ["咒术师"] = @"images\characters\survivors\zhoushushi.png",
        ["大副"] = @"images\characters\survivors\dafu.png",
        ["弓箭手"] = @"images\characters\survivors\gongjianshou.png",
        ["机械师"] = @"images\characters\survivors\jixieshi.png",
        ["空军"] = @"images\characters\survivors\kongjun.png",
        ["盲女"] = @"images\characters\survivors\mangnv.png",
        ["骑士"] = @"images\characters\survivors\qishi.png",
        ["守墓人"] = @"images\characters\survivors\shoumuren.png",
        ["小说家"] = @"images\characters\survivors\xiaoshuojia.png",
        ["佣兵"] = @"images\characters\survivors\yongbing.png",
        ["作曲家"] = @"images\characters\survivors\zuoqujia.png",
        ["调酒师"] = @"images\characters\survivors\tiaojiushi.png",
        ["古董商"] = @"images\characters\survivors\gudongshang.png",
        ["祭司"] = @"images\characters\survivors\jisi.png",
        ["哭泣小丑"] = @"images\characters\survivors\kuqi-xiaochou.png",
        ["冒险家"] = @"images\characters\survivors\maoxianjia.png",
        ["气象学家"] = @"images\characters\survivors\qixiangxuejia.png",
        ["玩具商"] = @"images\characters\survivors\wanjushang.png",
        ["心理学家"] = @"images\characters\survivors\xinlixuejia.png",
        ["邮差"] = @"images\characters\survivors\youchai.png",
        ["逃脱大师"] = @"images\characters\survivors\tuotuo-dashi.png",
        ["幻灯师"] = @"images\characters\survivors\huandengshi.png",
        ["斗牛士"] = @"images\characters\survivors\douniushi.png",
        ["神童"] = @"images\characters\survivors\shentong.png",
        ["默剧艺人"] = @"images\characters\survivors\moju-yiren.png",
    };

    /// <summary>监管者：名字 → 相对路径（抓取失败的没有键）。</summary>
    private static readonly Dictionary<string, string> Hunters = new(StringComparer.Ordinal)
    {
        ["26号守卫"] = @"images\characters\hunters\26haoshouwei.png",
        ["爱哭鬼"] = @"images\characters\hunters\aikugui.png",
        ["跛脚羊"] = @"images\characters\hunters\bojiaoyang.png",
        ["雕刻家"] = @"images\characters\hunters\diaokejia.png",
        ["疯眼"] = @"images\characters\hunters\fengyan.png",
        ["红蝶"] = @"images\characters\hunters\hongdie.png",
        ["黄衣之主"] = @"images\characters\hunters\huangyizhizhu.png",
        ["杰克"] = @"images\characters\hunters\jieke.png",
        ["鹿头"] = @"images\characters\hunters\lutou.png",
        ["孽蜥"] = @"images\characters\hunters\niexi.png",
        ["摄影师"] = @"images\characters\hunters\sheyingshi.png",
        ["使徒"] = @"images\characters\hunters\shitu.png",
        ["宿伞之魂"] = @"images\characters\hunters\susanzhihun.png",
        ["小提琴家"] = @"images\characters\hunters\xiaotiqinjia.png",
        ["隐士"] = @"images\characters\hunters\yinshi.png",
        ["渔女"] = @"images\characters\hunters\yunv.png",
        ["博士"] = @"images\characters\hunters\boshi.png",
        ["厂长"] = @"images\characters\hunters\changzhang.png",
        ["噩梦"] = @"images\characters\hunters\emeng.png",
        ["歌剧演员"] = @"images\characters\hunters\gejuyanyuan.png",
        ["红夫人"] = @"images\characters\hunters\hongfuren.png",
        ["记录员"] = @"images\characters\hunters\jiluyuan.png",
        ["蜡像师"] = @"images\characters\hunters\laxiangshi.png",
        ["梦之女巫"] = @"images\characters\hunters\mengzhinvwu.png",
        ["破轮"] = @"images\characters\hunters\polun.png",
        ["时空之影"] = @"images\characters\hunters\shikongzhiying.png",
        ["守夜人"] = @"images\characters\hunters\shouyeren.png",
        ["小丑"] = @"images\characters\hunters\xiaochou.png",
        ["喧嚣"] = @"images\characters\hunters\xuanxiao.png",
        ["愚人金"] = @"images\characters\hunters\yurejin.png",
        ["蜘蛛"] = @"images\characters\hunters\zhizhu.png",
        ["杂货商"] = @"images\characters\hunters\zahuoshang.png",
        ["台球手"] = @"images\characters\hunters\taiqiushou.png",
        ["女王蜂"] = @"images\characters\hunters\nvwangfeng.png",
        ["心兽"] = @"images\characters\hunters\xinshou.png",
        ["牙医"] = @"images\characters\hunters\yayi.png",
    };

    /// <summary>地图：名字 → 相对路径（抓取失败的没有键）。</summary>
    private static readonly Dictionary<string, string> Maps = new(StringComparer.Ordinal)
    {
        ["军工厂"] = @"images\maps\armsfactory.png",
        ["红教堂"] = @"images\maps\theredchurch.png",
        ["圣心医院"] = @"images\maps\sacredhearthospital.png",
        ["里奥的回忆"] = @"images\maps\leosmemory.png",
        ["月亮河公园"] = @"images\maps\moonlitriverpark.png",
        ["湖景村"] = @"images\maps\lakesidevillage.png",
        ["永眠镇"] = @"images\maps\eversleepingtown.png",
        ["唐人街"] = @"images\maps\chinatown.png",
        ["不归林"] = @"images\maps\darkwoods.png",
    };

    /// <summary>
    /// 求生者**全身立绘**（1.0.45）：名字 → 相对路径。由同名图标路径派生到 <c>full\</c> 子目录，
    /// 与图标一一对应、永不撞路径。本轮 dwrg.wiki **89 / 89 全部抓到**（53 求生 + 36 监管），
    /// 所以每张图标都有对应的立绘；文件若被用户删掉，<see cref="GamePoolItem.IsFullImageMissing"/>
    /// 会判成缺立绘，渲染层回退到图标。
    /// </summary>
    private static readonly Dictionary<string, string> FullSurvivors = ToFullDirectory(Survivors, "survivors");

    /// <summary>监管者全身立绘（1.0.45），规则同 <see cref="FullSurvivors"/>。</summary>
    private static readonly Dictionary<string, string> FullHunters = ToFullDirectory(Hunters, "hunters");

    /// <summary>把图标路径里的 <c>\characters\&lt;kind&gt;\</c> 换成 <c>\characters\&lt;kind&gt;\full\</c>。</summary>
    private static Dictionary<string, string> ToFullDirectory(Dictionary<string, string> icons, string kindSegment)
    {
        string marker = "\\" + kindSegment + "\\";
        return icons.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Replace(marker, marker + "full\\", StringComparison.Ordinal),
            StringComparer.Ordinal);
    }

    /// <summary>取某个默认条目的图片相对路径；没有（= 抓取失败 / 新角色）返回 null。</summary>
    public static string? For(GamePoolKind kind, string name) => kind switch
    {
        GamePoolKind.Survivor => Survivors.TryGetValue(name, out var s) ? s : null,
        GamePoolKind.Hunter => Hunters.TryGetValue(name, out var h) ? h : null,
        _ => Maps.TryGetValue(name, out var m) ? m : null,
    };

    /// <summary>取某个默认条目的**全身立绘**相对路径；没有（= 缺立绘 / 地图）返回 null。</summary>
    public static string? ForFull(GamePoolKind kind, string name) => kind switch
    {
        GamePoolKind.Survivor => FullSurvivors.TryGetValue(name, out var s) ? s : null,
        GamePoolKind.Hunter => FullHunters.TryGetValue(name, out var h) ? h : null,
        _ => null,   // 地图本轮没有全身立绘（只有角色选择用）
    };
}
