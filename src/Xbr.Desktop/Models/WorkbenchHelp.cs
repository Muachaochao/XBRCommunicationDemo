namespace Xbr.Desktop.Models;

public sealed record ReleaseItem(string Number, string Area, string Description, string Query)
{
    // Summarized from the HSL 13.0.4 start page. The targets only filter
    // the catalog, including legacy entries, and never connect to equipment.
    public static readonly ReleaseItem[] All =
    [
        new("01", "TCP 连接", "首次连接和自动重连成功时，可通知协议层恢复订阅。", "TCP"),
        new("02", "Open Protocol", "新增连接事件和报警订阅，重连后恢复订阅状态。", "OpenProtocol"),
        new("03", "HTTP 服务端", "修正异步任务、文件传输、路径参数和大文件跨域处理。", "FormHttpServer"),
        new("04", "HTTP 跨域", "动态来源使用 Vary 头区分不同请求来源的缓存。", "FormHttpServer"),
        new("05", "Web 请求", "请求头覆盖行为更一致，自定义认证头可独立配置。", "FormHttpClient"),
        new("06", "MQTT", "修复 API 签名过滤后尾部逗号的问题。", "MQTT"),
        new("07", "基恩士 Nano", "新增 ZF0 至 ZF131071 地址，越界时返回错误。", "FormKeyenceNanoServer"),
        new("08", "FANUC 0i", "数控数据源增加参数读取。", "FormCncFanuc"),
        new("09", "西门子 S7", "修复多块读取时字节对齐导致的数据解析问题。", "FormS7Server"),
        new("10", "HTTP 客户端", "新增请求预览、接口保存和历史管理，历史可保留 200 条。", "FormHttpClient"),
        new("11", "HTTP 服务端", "可检索 RPC 接口，查看调用统计和会话详情。", "FormHttpServer"),
        new("12", "Open Protocol", "可切换报文视图、按订阅筛选，并查看报警消息。", "OpenProtocol"),
        new("13", "虚拟服务器", "同一协议可同时启动多个端口，服务日志支持独立刷新。", "Server"),
        new("14", "FANUC 模拟器", "模拟器提供可编辑的数据源与 XML 保存加载。", "FormFanucCncServer")
    ];
}

public sealed record KeyGuide(string Scope, string Description, string Keys)
{
    public static readonly KeyGuide[] All =
    [
        new("全局", "打开设备与命令，也可切换文档", "Ctrl + P"),
        new("全局", "查找设备和协议", "Ctrl + K"),
        new("全局", "打开保存列表并搜索", "Ctrl + B"),
        new("全局", "返回起始页", "Ctrl + Home"),
        new("全局", "查看版本说明", "F1"),
        new("全局", "打开工作台设置", "Ctrl + ,"),
        new("全局", "查看快捷键", "Ctrl + Shift + K"),
        new("调试", "在独立文档中启动本机示例", "F5"),
        new("调试", "打开虚拟服务器", "F6"),
        new("调试", "打开活动文档，定位设备", "F7"),
        new("调试", "查看报文日志", "Ctrl + L"),
        new("文档", "切换到下一个设备", "Ctrl + Tab"),
        new("文档", "切换到上一个设备", "Ctrl + Shift + Tab"),
        new("实时曲线", "放大或还原当前曲线", "F11"),
        new("文档", "保存连接、点表和曲线样式", "Ctrl + S"),
        new("文档", "另存为新连接", "Ctrl + Shift + S"),
        new("文档", "复制当前连接，保持断开", "Ctrl + Shift + D"),
        new("文档", "重新打开上次关闭的设备，保持断开", "Ctrl + Shift + T"),
        new("文档", "最大化或还原当前文档组", "Ctrl + M"),
        new("文档", "关闭活动文档", "Ctrl + W"),
        new("设备列表", "展开分组或移至首个子项", "→"),
        new("设备列表", "折叠分组或返回上级", "←"),
        new("设备列表", "打开选中的设备", "Enter"),
        new("设备列表", "添加或移除常用设备", "Ctrl + D"),
        new("保存列表", "定位或打开选中的连接", "Enter"),
        new("保存列表", "在独立文档打开选中的连接", "Ctrl + Enter"),
        new("保存列表", "重命名连接或分组", "F2"),
        new("保存列表", "确认移除连接或整个分组", "Delete")
    ];
}
