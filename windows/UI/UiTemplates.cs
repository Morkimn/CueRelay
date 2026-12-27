using System.IO;
using System.Windows.Markup;
using W = System.Windows;
using C = System.Windows.Controls;
using A = System.Windows.Media.Animation;
using B = System.Windows.Media.Imaging;

namespace PocketPlayer;

/// <summary>
/// Shared WPF ControlTemplates, animations, and media formatting utilities.
/// </summary>
internal static class UiTemplates
{
    public static W.Style CreateButtonStyle() => (W.Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Button}">
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="HorizontalContentAlignment" Value="Center"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="{x:Type Button}">
                <Border x:Name="Surface" Background="{TemplateBinding Background}"
                        CornerRadius="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}"
                        Padding="{TemplateBinding Padding}">
                  <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                    VerticalAlignment="Center" RecognizesAccessKey="True"/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="Opacity" Value=".87"/></Trigger>
                  <Trigger Property="IsPressed" Value="True"><Setter TargetName="Surface" Property="Opacity" Value=".68"/></Trigger>
                  <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Surface" Property="Opacity" Value=".46"/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    public static readonly W.DependencyProperty RowRadiusProperty = W.DependencyProperty.RegisterAttached(
        "RowRadius", typeof(W.CornerRadius), typeof(UiTemplates),
        new W.PropertyMetadata(new W.CornerRadius(21)));

    public static void SetRowRadius(W.DependencyObject target, W.CornerRadius value) => target.SetValue(RowRadiusProperty, value);
    public static W.CornerRadius GetRowRadius(W.DependencyObject target) => (W.CornerRadius)target.GetValue(RowRadiusProperty);

    public static C.ControlTemplate CreateSwitchTemplate() => (C.ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            xmlns:p="clr-namespace:PocketPlayer;assembly=CueRelay"
            TargetType="{x:Type CheckBox}">
            <Border Background="{TemplateBinding Background}"
                    CornerRadius="{Binding (p:UiTemplates.RowRadius), RelativeSource={RelativeSource TemplatedParent}}"
                    Padding="8,5,10,5">
                <DockPanel LastChildFill="True">
                    <Border x:Name="Track" DockPanel.Dock="Right" Width="48" Height="28" CornerRadius="14"
                            Background="{TemplateBinding BorderBrush}">
                        <Ellipse x:Name="Knob" Width="22" Height="22" HorizontalAlignment="Left"
                                 Margin="3,0" Fill="#96929D">
                            <Ellipse.RenderTransform><TranslateTransform/></Ellipse.RenderTransform>
                        </Ellipse>
                    </Border>
                    <ContentPresenter VerticalAlignment="Center"/>
                </DockPanel>
            </Border>
            <ControlTemplate.Triggers>
                <Trigger Property="IsChecked" Value="True">
                    <Setter TargetName="Track" Property="Background" Value="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}"/>
                    <Setter TargetName="Knob" Property="Fill" Value="{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}"/>
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                    <Setter Property="Opacity" Value=".62"/>
                </Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static C.ControlTemplate CreateTrackTemplate(bool wavy) => (C.ControlTemplate)XamlReader.Parse($$$"""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:p="clr-namespace:PocketPlayer;assembly=CueRelay"
            TargetType="{x:Type Slider}">
            <Grid Background="Transparent">
                <p:WaveTrack Wavy="{{{wavy}}}" Fraction="{TemplateBinding Value}" Played="{TemplateBinding Foreground}"
                    Rest="{TemplateBinding Background}" IsHitTestVisible="False"/>
                <Track x:Name="PART_Track" VerticalAlignment="Center">
                    <Track.DecreaseRepeatButton>
                        <RepeatButton Command="{x:Static Slider.DecreaseLarge}" Opacity="0"/>
                    </Track.DecreaseRepeatButton>
                    <Track.Thumb>
                        <Thumb Width="14" Height="27">
                            <Thumb.Template>
                                <ControlTemplate TargetType="{x:Type Thumb}">
                                    <Border Background="Transparent">
                                        <Ellipse Width="10" Height="10"
                                          Fill="{Binding Foreground, RelativeSource={RelativeSource AncestorType=Slider}}"/>
                                    </Border>
                                </ControlTemplate>
                            </Thumb.Template>
                        </Thumb>
                    </Track.Thumb>
                    <Track.IncreaseRepeatButton>
                        <RepeatButton Command="{x:Static Slider.IncreaseLarge}" Opacity="0"/>
                    </Track.IncreaseRepeatButton>
                </Track>
            </Grid>
        </ControlTemplate>
        """);

    public static C.ControlTemplate CreateDrawerScrollTemplate() => (C.ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ScrollViewer}">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <ScrollContentPresenter x:Name="PART_ScrollContentPresenter" Content="{TemplateBinding Content}"
                    ContentTemplate="{TemplateBinding ContentTemplate}" CanContentScroll="{TemplateBinding CanContentScroll}"/>
                <ScrollBar x:Name="PART_VerticalScrollBar" Grid.Column="1" Orientation="Vertical"
                    Width="15" Margin="4,0,0,0" Focusable="False"
                    Visibility="{TemplateBinding ComputedVerticalScrollBarVisibility}"
                    Maximum="{TemplateBinding ScrollableHeight}" ViewportSize="{TemplateBinding ViewportHeight}"
                    Value="{Binding VerticalOffset, RelativeSource={RelativeSource TemplatedParent}, Mode=OneWay}"
                    Background="{TemplateBinding Background}" Foreground="{TemplateBinding Foreground}">
                    <ScrollBar.Template>
                        <ControlTemplate TargetType="{x:Type ScrollBar}">
                            <Grid Background="Transparent">
                                <Border Width="4" Background="{TemplateBinding Background}" CornerRadius="2"/>
                                <Track x:Name="PART_Track" IsDirectionReversed="True">
                                    <Track.DecreaseRepeatButton>
                                        <RepeatButton Command="{x:Static ScrollBar.PageUpCommand}" Focusable="False">
                                            <RepeatButton.Template>
                                                <ControlTemplate TargetType="{x:Type RepeatButton}"><Border Background="Transparent"/></ControlTemplate>
                                            </RepeatButton.Template>
                                        </RepeatButton>
                                    </Track.DecreaseRepeatButton>
                                    <Track.Thumb>
                                        <Thumb MinHeight="24">
                                            <Thumb.Template>
                                                <ControlTemplate TargetType="{x:Type Thumb}">
                                                    <Grid Background="Transparent">
                                                        <Border x:Name="Handle" Width="6" CornerRadius="3" Opacity=".52"
                                                            Background="{Binding Foreground, RelativeSource={RelativeSource AncestorType=ScrollBar}}"/>
                                                    </Grid>
                                                    <ControlTemplate.Triggers>
                                                        <Trigger Property="IsMouseOver" Value="True">
                                                            <Setter TargetName="Handle" Property="Opacity" Value=".84"/>
                                                        </Trigger>
                                                        <Trigger Property="IsDragging" Value="True">
                                                            <Setter TargetName="Handle" Property="Opacity" Value="1"/>
                                                        </Trigger>
                                                    </ControlTemplate.Triggers>
                                                </ControlTemplate>
                                            </Thumb.Template>
                                        </Thumb>
                                    </Track.Thumb>
                                    <Track.IncreaseRepeatButton>
                                        <RepeatButton Command="{x:Static ScrollBar.PageDownCommand}" Focusable="False">
                                            <RepeatButton.Template>
                                                <ControlTemplate TargetType="{x:Type RepeatButton}"><Border Background="Transparent"/></ControlTemplate>
                                            </RepeatButton.Template>
                                        </RepeatButton>
                                    </Track.IncreaseRepeatButton>
                                </Track>
                            </Grid>
                        </ControlTemplate>
                    </ScrollBar.Template>
                </ScrollBar>
            </Grid>
        </ControlTemplate>
        """);

    public static A.DoubleAnimation Ease(double from, double to, int milliseconds) =>
        new(from, to, new W.Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            EasingFunction = new A.CubicEase { EasingMode = A.EasingMode.EaseOut }
        };

    public static A.DoubleAnimation Bounce(double from, double to, int milliseconds) =>
        new(from, to, new W.Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            EasingFunction = new A.BackEase { EasingMode = A.EasingMode.EaseOut, Amplitude = .57 }
        };

    public static B.BitmapImage DecodeBitmap(byte[] data)
    {
        using var stream = new MemoryStream(data);
        var image = new B.BitmapImage();
        image.BeginInit();
        image.CacheOption = B.BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static string TimeLabel(long position)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, position));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}"
            : $"{time.Minutes}:{time.Seconds:D2}";
    }
}
