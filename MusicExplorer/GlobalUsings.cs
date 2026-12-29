global using System.IO;
// プロジェクトの名前空間 MusicExplorer.Application と System.Windows.Application の衝突を避ける
global using WpfApplication = System.Windows.Application;
// ViewModel は macOS 版（MusicExplorer.Mac）とソースを共有する。OS ごとに違う型は、両方の GlobalUsings.cs で同じ名前の別名にする
global using Clipboard = System.Windows.Clipboard;
global using CollectionViewSource = System.Windows.Data.CollectionViewSource;
global using Dispatcher = System.Windows.Threading.Dispatcher;
global using DispatcherPriority = System.Windows.Threading.DispatcherPriority;
global using ICollectionView = System.ComponentModel.ICollectionView;
global using ImageSource = System.Windows.Media.ImageSource;
global using TaskbarItemProgressState = System.Windows.Shell.TaskbarItemProgressState;
