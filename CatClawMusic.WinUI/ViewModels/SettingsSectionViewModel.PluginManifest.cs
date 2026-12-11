using System;
using System.Threading.Tasks;
using CatClawMusic.Core.Plugins;

namespace CatClawMusic.WinUI.ViewModels;

/// <summary>
/// 插件中心「plugin.json 编辑」部分（对齐 Android LxScriptsScreen 的脚本管理入口）：
/// 读当前选中插件的清单原文、校验后写回，保存成功自动重新扫描。
/// </summary>
public sealed partial class SettingsSectionViewModel
{
    private string _pluginManifestText = "";
    private string _pluginManifestStatus = "";

    public string PluginManifestText
    {
        get => _pluginManifestText;
        set
        {
            if (_pluginManifestText == value) return;
            _pluginManifestText = value ?? "";
            OnPropertyChanged();
        }
    }

    public string PluginManifestStatus
    {
        get => _pluginManifestStatus;
        private set
        {
            if (_pluginManifestStatus == value) return;
            _pluginManifestStatus = value;
            OnPropertyChanged();
        }
    }

    /// <summary>把选中插件的 plugin.json 读进编辑器。</summary>
    public async Task LoadPluginManifestAsync()
    {
        InstalledPluginRow? row = _selectedPlugin;
        if (row is null)
        {
            PluginManifestStatus = "先在已安装列表里选中一个插件。";
            return;
        }

        try
        {
            string? text = await _pluginInstaller.ReadManifestAsync(row.Id).ConfigureAwait(true);
            if (text is null)
            {
                PluginManifestStatus = "读不到该插件的 plugin.json（可能已被删除）。";
                return;
            }
            PluginManifestText = text;
            PluginManifestStatus = "已加载：" + (row.Id.Length > 0 ? row.Id : row.Title);
        }
        catch (Exception ex)
        {
            PluginManifestStatus = "读取失败：" + ex.Message;
        }
    }

    /// <summary>校验并写回选中插件的 plugin.json；成功后重新扫描插件目录。</summary>
    public async Task SavePluginManifestAsync()
    {
        InstalledPluginRow? row = _selectedPlugin;
        if (row is null)
        {
            PluginManifestStatus = "先在已安装列表里选中一个插件。";
            return;
        }

        try
        {
            PluginManifestSaveResult result = await _pluginInstaller
                .SaveManifestAsync(row.Id, PluginManifestText)
                .ConfigureAwait(true);
            if (!result.Ok)
            {
                PluginManifestStatus = "保存失败：" + (result.Error ?? "未知错误");
                return;
            }

            PluginManifestStatus = "已保存，正在重新扫描插件目录…";
            await RefreshPluginsAsync().ConfigureAwait(true);
            RebuildMarketRows();
            PluginManifestStatus = "清单已保存并重新扫描；若插件正在运行，请停止后重新启动让新配置生效。";
        }
        catch (Exception ex)
        {
            PluginManifestStatus = "保存失败：" + ex.Message;
        }
    }
}
