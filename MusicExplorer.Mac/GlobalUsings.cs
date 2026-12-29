global using System.IO;
// ViewModel は Windows 版（MusicExplorer）とソースを共有する。OS ごとに違う型は、両方の GlobalUsings.cs で同じ名前の別名にする
global using Dispatcher = Avalonia.Threading.Dispatcher;
global using DispatcherPriority = Avalonia.Threading.DispatcherPriority;
global using ImageSource = Avalonia.Media.IImage;
global using ICollectionView = Avalonia.Collections.DataGridCollectionView;
