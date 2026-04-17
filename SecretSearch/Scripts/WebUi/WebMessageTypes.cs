namespace SecretSearch.WebUi;

/// <summary>Сообщения C# → JavaScript (postMessage в сторону страницы).</summary>
public static class WebOutbound
{
    public const string State = "ui.state";
    public const string Error = "ui.error";
}

/// <summary>Сообщения JavaScript → C# (<see cref="Microsoft.Web.WebView2.Core.CoreWebView2.WebMessageReceived"/>).</summary>
public static class WebInbound
{
    public const string Ready = "host.ready";

    public const string SetTab = "host.setTab";

    public const string ContentPickRoot = "host.content.pickRoot";
    public const string ContentAddRoot = "host.content.addRoot";
    public const string ContentRemoveRoot = "host.content.removeRoot";
    public const string ContentApplyFilter = "host.content.applyFilter";
    public const string ContentSetFilterDraft = "host.content.setFilterDraft";
    public const string ContentPatchSettings = "host.content.patchSettings";
    public const string ContentAddKeyword = "host.content.addKeyword";
    public const string ContentRemoveKeyword = "host.content.removeKeyword";
    public const string ContentAddExtension = "host.content.addExtension";
    public const string ContentRemoveExtension = "host.content.removeExtension";
    public const string ContentSetSelected = "host.content.setSelected";
    public const string ContentStartSearch = "host.content.startSearch";
    public const string ContentStopSearch = "host.content.stopSearch";
    public const string ContentSkipFile = "host.content.skipFile";
    public const string ContentOpenFile = "host.content.openFile";
    public const string ContentOpenFolder = "host.content.openFolder";
    public const string ContentCopyPath = "host.content.copyPath";
    public const string ContentDelete = "host.content.delete";
    public const string ContentCleanWordCache = "host.content.cleanWordCache";
    public const string ContentCleanExcelCache = "host.content.cleanExcelCache";

    public const string BackupsOpen = "host.backups.open";

    public const string IndexPickFolder = "host.index.pickFolder";
    public const string IndexSetRootChecked = "host.index.setRootChecked";
    public const string IndexRemoveRoot = "host.index.removeRoot";
    public const string IndexSetSearchText = "host.index.setSearchText";
    public const string IndexLoadNtfs = "host.index.loadNtfs";
    public const string IndexOpenFile = "host.index.openFile";
    public const string IndexOpenFolder = "host.index.openFolder";
    public const string IndexDelete = "host.index.delete";
}
