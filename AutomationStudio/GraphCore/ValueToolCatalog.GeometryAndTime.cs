using AutomationStudioWpf.Graph;
using static AutomationStudioWpf.Graph.NodeKind;

namespace AutomationStudioWpf.GraphCore;

public static partial class ValueToolCatalog
{
    private static IEnumerable<ValueTool> GeometryAndTime()
    {
        var a = Point("a", "坐标 A");
        var b = Point("b", "坐标 B");
        var point = Result(PinKind.Vector2D, "坐标");
        var number = Result(PinKind.Float, "浮点");
        yield return new(PiConstant, "pi", "圆周率 π", "数学/常量", "π", "圆周率，约为 3.14159。", "pi 圆周率", number);
        yield return new(TauConstant, "tau", "整圆弧度 τ", "数学/常量", "2π", "一整圈等于 2π 弧度。", "tau pi 周期", number);
        yield return new(PointAdd, "point_add", "坐标相加", Position, "A + B", "分别相加两点的 X、Y 分量。", "向量加法 add point vector2d", point, a, b);
        yield return new(PointScale, "point_scale", "缩放坐标", Position, "×", "X、Y 同乘一个比例，四舍五入到整数像素。", "点乘比例 缩放向量 scale vector2d", point, Location, Real("scale", "比例", 1));
        yield return new(PointRotate, "point_rotate", "旋转坐标", Position, "ROTATE", "围绕中心旋转指定角度。屏幕坐标正角顺时针，输出四舍五入到整数像素。", "旋转点 rotate vector2d", point,
            Location, Point("pivot", "中心"), Real("angle", "角度", 90));
        yield return new(PointDot, "point_dot", "二维点积", Position, "DOT", "将两个坐标视作从原点出发的向量，返回 X1×X2 + Y1×Y2。", "向量点积 dot product 2d", number, a, b);
        yield return new(PointCross, "point_cross", "二维叉积", Position, "CROSS", "返回 X1×Y2 − Y1×X2。屏幕坐标中正值代表 B 在 A 的顺时针方向。", "向量叉积 cross product 2d", number, a, b);
        yield return new(PointDistanceSquared, "point_distance_squared", "坐标距离平方", Position, "D²", "不做开方，适合直接比较多个目标的远近。与 10 像素比较时使用 100。", "距离平方 distance squared 2d", number, a, b);
        yield return new(RectIntersects, "rect_intersects", "矩形相交", Position, "OVERLAP", "两个矩形有正面积的交集时为真。边缘相接不算重叠。", "区域重叠 rect intersects overlap", Flag,
            Rect with { Name = "a", Label = "矩形 A" }, Rect with { Name = "b", Label = "矩形 B" });

        const string time = "数据/时间";
        var stamp = new ValueInput("time", "日期时间", PinKind.DateTime, "2000-01-01T00:00:00Z");
        var date = Result(PinKind.DateTime, "日期时间");
        yield return new(UtcNow, "utc_now", "当前 UTC 时间", time, "UTC", "读取当前协调世界时。同一消费动作共享一次取值。", "utc now 时间戳", date);
        yield return new(TextToDate, "text_to_date", "文本转日期时间", Convert, "STR → TIME",
            "解析完整日期时间，建议使用 ISO 8601。无时区时按 UTC 解释，失败不输出时间。", "字符串转时间 parse datetime date time",
            [Out("value", "日期时间", PinKind.DateTime), Valid], T("text", "文本", "2026-01-01T09:00:00+08:00"));
        yield return new(MakeDate, "make_date", "创建日期时间", time, "DATE",
            "组合日期和时刻。时差以分钟为单位，UTC 为 0，北京时间填 480。日期须存在。", "组合时间 make date time datetime", date,
            I("year", "年", 2026, 1, 9999), I("month", "月", 1, 1, 12), I("day", "日", 1, 1, 31), I("hour", "时", 0, 0, 23),
            I("minute", "分", 0, 0, 59), I("second", "秒", 0, 0, 59), I("ms", "毫秒", 0, 0, 999), I("offset", "UTC 时差（分）", 0, -840, 840));
        yield return new(BreakDate, "break_date", "拆分日期时间", time, "Y M D",
            "按输入自带的时区拆分。星期一为 1，星期日为 7。可将小时、分钟、星期等接到比较或分支节点。", "拆分时间 星期 几点 break date time datetime weekday",
            [Out("year","年",PinKind.Integer),Out("month","月",PinKind.Integer),Out("day","日",PinKind.Integer),
             Out("hour","时",PinKind.Integer),Out("minute","分",PinKind.Integer),Out("second","秒",PinKind.Integer),
             Out("ms","毫秒",PinKind.Integer),Out("offset","UTC 时差（分）",PinKind.Integer),Out("weekday","星期",PinKind.Integer)], stamp);
        yield return new(DateAddSeconds, "date_add_seconds", "日期加减秒数", time, "+ s", "秒数为负则向前移动；保留原时差，支持小数秒。", "时间偏移 add seconds timespan", date, stamp, Real("seconds", "秒数", 1));
        yield return new(DateDiffSeconds, "date_diff_seconds", "时间差（秒）", time, "Δt",
            "结束减开始，按同一 UTC 时间线计算，支持跨天和不同时差。", "日期时间差 耗时 减法 datetime difference timespan total seconds", Result(PinKind.Float, "秒数"),
            stamp with { Name = "start", Label = "开始" }, stamp with { Name = "end", Label = "结束", Initial = "2000-01-01T00:01:00Z" });
    }
}
