using System.Windows;
using System.IO;
using AutomationStudioWpf.Graph;
using AutomationStudioWpf.Interaction;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf;

public partial class MainWindow
{
    private void SaveGraphAs_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitEditorInputs() || !ActivateBrowserTarget("导出图表", allowLibrary: true)) return;
        var controller = _activeEditorSession is null
            ? _activeAssetController
            : GetSessionActiveAssetController(_activeEditorSession);
        if (controller is null || controller.ActiveItem is null)
        {
            SetStatus("没有可导出的当前图表。");
            return;
        }
        try
        {
            ApplyInspectorChanges();
            controller.SaveAs();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            SetStatus($"导出失败：{ex.Message}");
            ThemedDialog.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenGraph_Click(object sender, RoutedEventArgs e)
    {
        ImportExternalGraph();
    }

    private void ImportExternalGraph()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "外部导入",
            Filter = "项目包或图表|*.aspack;*.json|项目包 (*.aspack)|*.aspack|图表 (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dialog.ShowDialog(this) != true)
            return;

        ImportWorkspaceFile(dialog.FileName);
    }

    private void ImportWorkspaceFile(string path)
    {
        if (IsExecuting || _projectBusy || _isClosing) return;
        if (Path.GetExtension(path).Equals(".aspack", StringComparison.OrdinalIgnoreCase))
            _ = ImportProjectAsync(path);
        else ImportGraphFromPath(path);
    }

    private void ImportGraphFromPath(string path)
    {
        if (IsExecuting) return;
        try
        {
            var graph = GraphListController.ReadGraphFile(path);
            GraphResources.ResolveImportedPaths(graph, path);
            // A browser import has no visible target graph. Create a separate asset instead of modifying a hidden tab.
            if (AssetsMaximized || _activeContentAsset is null || _activeContentAsset.IsPractice)
            {
                CreateAssetFromImportedGraph(graph, path);
                return;
            }
            if (_activeContentAsset.Kind == ContentAssetKind.FunctionLibrary && graph.AssetKind != GraphAssetKind.Function)
                throw new InvalidOperationException("函数库只能导入函数图。事件图请导入脚本资产。");
            if (_activeContentAsset.Kind is not (ContentAssetKind.Script or ContentAssetKind.FunctionLibrary))
                throw new InvalidOperationException("请选择脚本或函数库资产后再导入图表。");

            // Commit the previous controller before crossing graph kinds. Otherwise
            // saving the session can write the new function into the old event graph.
            CommitCurrentSessionToAsset();
            var controller = GetControllerForKind(graph.AssetKind);
            var previous = _activeAssetController;
            bool suppressed = _suppressGraphChangedDirty;
            try
            {
                _suppressGraphChangedDirty = true;
                controller.ImportGraph(graph, path, persistAfterLoad: false);
            }
            catch
            {
                if (previous?.ActiveItem is { } old) previous.ReloadItemWithoutPersist(old);
                else _editorService.ClearGraph();
                throw;
            }
            finally { _suppressGraphChangedDirty = suppressed; }
            SetSessionActiveGraphController(_activeEditorSession, controller);
            ScheduleFitActiveGraphToView();
            CommitCurrentSessionToAsset();
            MarkCurrentContentDirty();
            UpdateGraphSectionVisibility();
            UpdateEditorSessionChrome();
            TryCheckpointWorkspace(showPrompt: true);
        }
        catch (Exception ex)
        {
            ThemedDialog.Show(this, ex.Message, "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CreateAssetFromImportedGraph(GraphFileModel graph, string sourcePath)
    {
        ContentAssetKind assetKind = graph.AssetKind == GraphAssetKind.Function
            ? ContentAssetKind.FunctionLibrary
            : ContentAssetKind.Script;
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        var asset = CreateContentAsset(assetKind, MakeUniqueContentName(baseName, _currentContentFolderId));
        asset.IsScriptEnabled = false;
        asset.ParentFolderId = _currentContentFolderId;
        var item = new GraphListItemViewModel
        {
            Kind = graph.AssetKind,
            Name = string.IsNullOrWhiteSpace(graph.Name) ? baseName : graph.Name,
            Graph = graph,
            EntryRole = GraphEntryRole.MainEvent,
            IsDirty = true,
            IsCompileDirty = true,
        };
        if (graph.AssetKind == GraphAssetKind.EventGraph)
        {
            asset.EventGraphs.Clear();
            asset.EventGraphs.Add(item);
        }
        else
        {
            asset.Functions.Add(item);
        }
        GraphStructureNormalizer.NormalizeContentAsset(asset);
        ContentBrowserItems.Add(asset);
        RememberAdded([asset], "导入图表");
        ShowPersonalAssets();
        RefreshContentBrowserViews();
        CheckpointWorkspace();
        OpenOrActivateAsset(asset, item, graph.AssetKind);
    }

    internal void PickParameter(EditorSurfaceContext context, NodeBaseViewModel node, PickPurpose purpose,
        Func<IReadOnlyList<ScreenPixelSampler>>? capture = null)
    {
        bool Valid() => !_isClosing && !IsExecuting && ReferenceEquals(_activeEditorSession, context.Session)
            && context.Session.Nodes.Contains(node) && node.IsSelected && NodePickBinding.CanPick(node, purpose);
        if (!Valid()) return;
        context.ApplyInspectorChanges();
        if (Window.GetWindow(context.Surface) is { } owner) ImageHitMarker.Clear(owner);
        Dispatcher.InvokeAsync(() =>
        {
            if (!Valid() || _mousePickController.IsActive || (capture is null && Window.GetWindow(context.Surface)?.IsActive != true)) return;
            _mousePickController.Start(purpose, selection =>
            {
                if (!Valid() || !context.InspectorController.ApplyExternal(node,
                    () => NodePickBinding.Apply(node, purpose, selection)))
                {
                    SetStatus("拾取已取消：当前节点或参数来源已改变。");
                    return;
                }
                SetStatus(purpose switch
                {
                    PickPurpose.Region => $"识别范围：({selection.Region.X}, {selection.Region.Y}) · {selection.Region.Width} × {selection.Region.Height} px",
                    PickPurpose.Template => $"已收录目标图片 · {selection.Region.Width} × {selection.Region.Height} px · 可直接测试",
                    PickPurpose.Window => $"已填入进程：{selection.ProcessName}",
                    PickPurpose.Color => $"已填入颜色：{selection.Sample.HexText}",
                    _ => $"已填入坐标：{selection.Sample.CoordinateText}",
                });
            }, capture);
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void MousePick_Click(object sender, RoutedEventArgs e)
    {
        if (IsExecuting || _isClosing) return;
        if (sender is System.Windows.Controls.MenuItem)
        {
            // Let WPF dismiss the menu before capturing the screen.
            Dispatcher.InvokeAsync(() =>
            {
                if (IsExecuting || _isClosing || !IsActive) return;
                if (sender is not System.Windows.Controls.MenuItem { Tag: string tag } ||
                    !Enum.TryParse<PickPurpose>(tag, out var mode))
                {
                    _mousePickController.Start();
                    return;
                }
                _mousePickController.Start(mode, result =>
                {
                    string text = mode switch
                    {
                        PickPurpose.Region => $"{result.Region.X},{result.Region.Y},{result.Region.Width},{result.Region.Height}",
                        PickPurpose.Window => result.ProcessName!,
                        PickPurpose.Multiple => string.Join(Environment.NewLine,
                            result.Points!.Select(p => $"{p.CoordinateText},{p.HexText}")),
                        PickPurpose.Color => result.Sample.HexText,
                        _ => result.Sample.CoordinateText,
                    };
                    SetStatus(ClipboardHelper.TrySetText(text) ? $"已复制：{text.Split('\n')[0]}" : "剪贴板写入失败。");
                });
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            return;
        }
        _mousePickController.Toggle();
    }

    private void ShowFinalCode_Click(object sender, RoutedEventArgs e)
    {
        if (ActivateBrowserTarget("查看伪代码", allowLibrary: true)) ShowFinalCodePreview();
    }

    private async Task RunActiveScriptFromToolbarAsync(Runtime.DebugLaunch? launch = null)
    {
        if (IsExecuting || _executionController.IsManualDebugRunning || _scriptRunManager.IsAnyHotkeyRunActive) return;
        if (!CommitEditorInputs()) return;
        if (PreviewScript is { } preview)
        {
            OpenContentAsset(preview);
            if (!ReferenceEquals(_activeEditorSession?.ContentAsset, preview)) return;
        }
        try
        {
            var startResult = await _scriptExecutionCoordinator.RunActiveAsync(launch);
            if (startResult == ScriptExecutionStartResult.NoScriptAsset)
                SetStatus("请选择一个脚本再试跑。");
        }
        catch (Exception ex)
        {
            Logging.Logger.Error($"试跑失败：{ex.Message}");
            SetStatus($"试跑失败：{ex.Message}");
        }
    }
}
