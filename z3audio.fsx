#if INTERACTIVE

#r "nuget: Avalonia, 11.3.13"
#r "nuget: Avalonia.Desktop, 11.3.13"
#r "nuget: Avalonia.Themes.Fluent, 11.3.13"
#r "nuget: Avalonia.Controls.DataGrid, 11.3.13"
#r "nuget: Avalonia.FuncUI, 1.5.2"
#r "nuget: FluentIcons.Avalonia, 2.0.321"
#r "nuget: FSharp.Data"
#r "nuget: LibVLCSharp"
#r "nuget: VideoLAN.LibVLC.Windows"
#r "nuget: Svg.Controls.Avalonia, 11.3.9.5"
#r "nuget: Tmds.DBus.Protocol, 0.92.0"

#endif

open System
open System.Collections.ObjectModel
open System.IO
open System.Runtime.InteropServices
open Avalonia
open Avalonia.Controls
open Avalonia.Data
open Avalonia.FuncUI
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Hosts
open Avalonia.Input
open Avalonia.Layout
open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Svg
open Avalonia.Threading
open FluentIcons.Avalonia
open FluentIcons.Common
open FSharp.Data
open FSharp.Data.JsonExtensions
open LibVLCSharp.Shared

[<AutoOpen>]
module SymbolIcon =
    open Avalonia.FuncUI.Types
    open Avalonia.FuncUI.Builder

    let create (attrs: IAttr<SymbolIcon> list) : IView<SymbolIcon> = ViewBuilder.Create<SymbolIcon> attrs

    type SymbolIcon with
        static member symbol<'t when 't :> SymbolIcon>(value: Symbol) : IAttr<'t> =
            AttrBuilder<'t>.CreateProperty<Symbol>(SymbolIcon.SymbolProperty, value, ValueNone)

type Track(id: int, title: string, artistId: int, artist: string, duration: string, downloadUrl: string, href: string) =
    member val Id = id with get, set
    member val Title = title with get, set
    member val Artist = artist with get, set
    member val ArtistId = artistId with get, set
    member val Duration = duration with get, set
    member val DownloadUrl = downloadUrl with get, set
    member val Href = href with get, set

module EmbeddedAssets =
    let defaultMusicSvg =
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="64" height="64">
  <rect x="6" y="6" width="52" height="52" rx="10" fill="#2D323B" stroke="#4C9AFF" stroke-width="3"/>
  <path d="M26 44V20l20-4v24" fill="none" stroke="#4C9AFF" stroke-width="3.5" stroke-linecap="round" stroke-linejoin="round"/>
  <circle cx="21" cy="44" r="5" fill="#4C9AFF"/>
  <circle cx="41" cy="40" r="5" fill="#4C9AFF"/>
</svg>"""

    let createWindowIcon () : WindowIcon =
        let iconPath = Path.Combine(__SOURCE_DIRECTORY__, "img", "Fsharp_logo.png")
        if File.Exists iconPath then
            new WindowIcon(new Bitmap(iconPath))
        else
            let svgImage = new SvgImage()
            svgImage.Source <- SvgSource.LoadFromSvg defaultMusicSvg
            let img = svgImage :> IImage
            let rtb = new RenderTargetBitmap(PixelSize(64, 64), Vector(96.0, 96.0))
            use ctx = rtb.CreateDrawingContext()
            img.Draw(ctx, Rect(0.0, 0.0, 64.0, 64.0), Rect(0.0, 0.0, 64.0, 64.0))
            new WindowIcon(rtb)

module Services =
    let libVlc =
        lazy
            (Core.Initialize()
             let vlcArgs =
                 if RuntimeInformation.IsOSPlatform OSPlatform.Linux then
                     [| "--network-caching=3000"; "--aout=alsa,pulse" |]
                 else
                     [| "--network-caching=3000" |]
             new LibVLC(vlcArgs))

[<AbstractClass; Sealed>]
type Views =
    static member main() =
        Component(fun ctx ->
            let data = ctx.useState (ObservableCollection<Track>([]))
            let selectedItem = ctx.useState<Option<Track>> None
            let searchButtonEnabled = ctx.useState true
            let downloadButtonEnabled = ctx.useState true
            let playEnabled = ctx.useState true
            let isPlaying = ctx.useState false
            let searchText = ctx.useState ""

            let currentMediaRef: Media option ref = ref None
            let currentTempFileRef: string option ref = ref None
            let playLock = obj ()

            let libVlc = Services.libVlc.Value

            let deleteTempFile (pathOpt: string option) =
                match pathOpt with
                | Some path ->
                    try
                        if File.Exists path then
                            File.Delete path
                    with _ -> ()
                | None -> ()

            let releaseMediaAndTemp () =
                match currentMediaRef.Value with
                | Some m ->
                    currentMediaRef.Value <- None
                    try
                        m.Dispose()
                    with _ -> ()
                | None -> ()

                let oldFile = currentTempFileRef.Value
                currentTempFileRef.Value <- None
                deleteTempFile oldFile

            let player =
                ctx.useState (
                    let _player = new MediaPlayer(libVlc)

                    _player.EndReached.Add(fun _ ->
                        Dispatcher.UIThread.Post(fun () ->
                            isPlaying.Set false
                            playEnabled.Set true))

                    _player.EncounteredError.Add(fun _ ->
                        Dispatcher.UIThread.Post(fun () ->
                            isPlaying.Set false
                            playEnabled.Set true))

                    _player.Stopped.Add(fun _ ->
                        Dispatcher.UIThread.Post(fun () ->
                            isPlaying.Set false
                            playEnabled.Set true))

                    _player)

            let stopAndReleasePlayer () =
                lock playLock (fun () ->
                    try
                        player.Current.Stop()
                    with _ -> ()
                    releaseMediaAndTemp ())

            ctx.useEffect (
                handler =
                    (fun _ ->
                        ctx.control.Unloaded.Add(fun _ ->
                            stopAndReleasePlayer ()
                            player.Current.Dispose()
                            if Services.libVlc.IsValueCreated then
                                Services.libVlc.Value.Dispose())),
                triggers = [ EffectTrigger.AfterInit ]
            )

            let baseUri = new Uri "https://m.z3.fm"

            let getAsyncSearch keyword =
                async {
                    let uri = new Uri(baseUri, "mp3/search")
                    let query = [ "keywords", keyword ]

                    let headers =
                        [ HttpRequestHeaders.Accept "application/json"
                          "x-requested-with", "XMLHttpRequest" ]

                    let! text =
                        Http.AsyncRequestString(uri.AbsoluteUri, httpMethod = "GET", query = query, headers = headers)

                    return text
                }

            let getTrack jsonVal =
                let id = jsonVal?id.AsInteger()
                let title = jsonVal?title.AsString()
                let artistId = jsonVal?artist_id.AsInteger()
                let artist = jsonVal?artist.AsString()
                let totalSec = jsonVal?duration.AsInteger()
                let t = TimeSpan.FromSeconds(float totalSec)
                let duration = String.Format("{0:D2}:{1:D2}", int t.TotalMinutes, t.Seconds)
                let href = jsonVal?href.AsString()
                let downloadUrl = "/download/" + id.ToString()
                Track(id, title, artistId, artist, duration, downloadUrl, href)

            let sanitizeFileName (name: string) =
                let invalidChars = Path.GetInvalidFileNameChars()
                name
                |> Seq.map (fun c -> if Array.contains c invalidChars then '_' else c)
                |> String.Concat
                |> fun s -> s.Trim()

            let getDownloadFileName (headers: Map<string, string>) (track: Track) =
                let fallback = sanitizeFileName $"{track.Artist} - {track.Title}.mp3"
                match headers.TryFind "Content-Disposition" with
                | Some cd when cd.Contains("filename=", StringComparison.OrdinalIgnoreCase) ->
                    let idx = cd.IndexOf("filename=", StringComparison.OrdinalIgnoreCase)
                    let raw = cd.Substring(idx + 9).Split([| ';'; ',' |]).[0].Trim().Trim('"')
                    let cleaned = sanitizeFileName raw
                    if String.IsNullOrWhiteSpace cleaned then fallback else cleaned
                | _ -> fallback

            let doSearch =
                async {
                    if not (String.IsNullOrWhiteSpace searchText.Current) then
                        Dispatcher.UIThread.Post(fun () -> searchButtonEnabled.Set false)
                        stopAndReleasePlayer ()
                        Dispatcher.UIThread.Post(fun () ->
                            isPlaying.Set false
                            selectedItem.Set None)

                        try
                            let! text = getAsyncSearch searchText.Current
                            let arrJson = JsonValue.Parse(text).AsArray()
                            let tracks = arrJson |> Seq.map getTrack |> Seq.toList |> ObservableCollection
                            Dispatcher.UIThread.Post(fun () -> data.Set tracks)
                        with ex ->
                            printfn "Search error: %A" ex

                        Dispatcher.UIThread.Post(fun () -> searchButtonEnabled.Set true)
                }

            let doDownload =
                async {
                    match selectedItem.Current with
                    | None -> ()
                    | Some track ->
                        let uri = new Uri(baseUri, track.DownloadUrl)
                        Dispatcher.UIThread.Post(fun () -> downloadButtonEnabled.Set false)

                        try
                            let! response = Http.AsyncRequest uri.AbsoluteUri

                            match response.Body with
                            | Binary bytes ->
                                let musicDir =
                                    let dir = Environment.GetFolderPath Environment.SpecialFolder.MyMusic
                                    if String.IsNullOrWhiteSpace dir then
                                        Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile, "Music")
                                    else
                                        dir
                                Directory.CreateDirectory(musicDir) |> ignore
                                let fileName = getDownloadFileName response.Headers track
                                let fullPath = Path.Combine(musicDir, fileName)
                                File.WriteAllBytes(fullPath, bytes)
                                printfn "Saved: %s" fullPath
                            | Text _ -> ()
                        with ex ->
                            printfn "Download error: %A" ex

                        Dispatcher.UIThread.Post(fun () -> downloadButtonEnabled.Set true)
                }

            let play =
                async {
                    match selectedItem.Current with
                    | None -> ()
                    | Some track ->
                        let uri = new Uri(baseUri, track.DownloadUrl)
                        Dispatcher.UIThread.Post(fun () -> playEnabled.Set false)

                        try
                            let! inputStream = Http.AsyncRequestStream uri.AbsoluteUri
                            use respStream = inputStream.ResponseStream
                            let tempFile = Path.Combine(Path.GetTempPath(), $"z3fm_{track.Id}_{Guid.NewGuid():N}.mp3")
                            do!
                                async {
                                    use fs = File.Create(tempFile)
                                    do! respStream.CopyToAsync(fs) |> Async.AwaitTask
                                }

                            let started =
                                lock playLock (fun () ->
                                    try
                                        player.Current.Stop()
                                    with _ -> ()
                                    releaseMediaAndTemp ()

                                    let media = new Media(libVlc, tempFile, FromType.FromPath)
                                    currentMediaRef.Value <- Some media
                                    currentTempFileRef.Value <- Some tempFile
                                    player.Current.Play media)

                            Dispatcher.UIThread.Post(fun () ->
                                isPlaying.Set started
                                playEnabled.Set true)
                        with ex ->
                            printfn "Play error: %A" ex
                            Dispatcher.UIThread.Post(fun () ->
                                isPlaying.Set false
                                playEnabled.Set true)
                }

            let playStop =
                async {
                    if isPlaying.Current || player.Current.IsPlaying then
                        Dispatcher.UIThread.Post(fun () ->
                            isPlaying.Set false
                            playEnabled.Set false)
                        stopAndReleasePlayer ()
                        Dispatcher.UIThread.Post(fun () -> playEnabled.Set true)
                    else
                        do! play
                }

            DockPanel.create
                [ DockPanel.children
                      [ Grid.create
                            [ DockPanel.dock Dock.Top
                              Grid.margin 4
                              Grid.columnDefinitions "*, Auto, Auto, Auto"
                              Grid.children
                                  [ TextBox.create
                                        [ Grid.column 0
                                          TextBox.margin 4
                                          TextBox.watermark "Search music"
                                          TextBox.horizontalAlignment HorizontalAlignment.Stretch
                                          TextBox.onKeyDown (fun e ->
                                              if e.Key = Key.Enter && searchButtonEnabled.Current then
                                                  Async.Start doSearch)
                                          TextBox.onTextChanged (fun e ->
                                              let v = if isNull e then "" else e.Trim()
                                              searchText.Set v) ]
                                    Button.create
                                        [ Grid.column 1
                                          Button.margin 2
                                          Button.content (
                                              SymbolIcon.create
                                                  [ SymbolIcon.width 24
                                                    SymbolIcon.height 24
                                                    SymbolIcon.symbol Symbol.Search ]
                                          )
                                          Button.isEnabled (
                                              searchButtonEnabled.Current
                                              && not (String.IsNullOrWhiteSpace searchText.Current)
                                          )
                                          Button.horizontalContentAlignment HorizontalAlignment.Center
                                          Button.onClick (fun _ -> Async.Start doSearch) ]
                                    Button.create
                                        [ Grid.column 2
                                          Button.margin 2
                                          Button.content (
                                              SymbolIcon.create
                                                  [ SymbolIcon.width 24
                                                    SymbolIcon.height 24
                                                    SymbolIcon.symbol (
                                                        if isPlaying.Current then Symbol.Stop else Symbol.Play
                                                    ) ]
                                          )
                                          Button.isEnabled (selectedItem.Current.IsSome && playEnabled.Current)
                                          Button.horizontalContentAlignment HorizontalAlignment.Center
                                          Button.onClick (fun _ -> Async.Start playStop) ]
                                    Button.create
                                        [ Grid.column 3
                                          Button.margin 2
                                          Button.content (
                                              SymbolIcon.create
                                                  [ SymbolIcon.width 24
                                                    SymbolIcon.height 24
                                                    SymbolIcon.symbol Symbol.ArrowDownload ]
                                          )
                                          Button.isEnabled (
                                              selectedItem.Current.IsSome && downloadButtonEnabled.Current
                                          )
                                          Button.horizontalContentAlignment HorizontalAlignment.Center
                                          Button.onClick (fun _ -> Async.Start doDownload) ] ] ]
                        DataGrid.create
                            [ DataGrid.isReadOnly true
                              DataGrid.items data.Current
                              DataGrid.onSelectedItemChanged (fun item ->
                                  (match box item with
                                   | null -> None
                                   | :? Track as i -> Some i
                                   | _ -> failwith "Something went horribly wrong!")
                                  |> selectedItem.Set)
                              DataGrid.columns
                                  [ DataGridTextColumn.create
                                        [ DataGridTextColumn.header "Artist"
                                          DataGridTextColumn.width (DataGridLength 200.0)
                                          DataGridTextColumn.binding (Binding "Artist") ]
                                    DataGridTextColumn.create
                                        [ DataGridTextColumn.header "Title"
                                          DataGridTextColumn.width (DataGridLength(490.0, DataGridLengthUnitType.Star))
                                          DataGridTextColumn.binding (Binding "Title") ]
                                    DataGridTextColumn.create
                                        [ DataGridTextColumn.header "Duration"
                                          DataGridTextColumn.width (DataGridLength 100.0)
                                          DataGridTextColumn.binding (Binding "Duration") ] ] ] ] ])

type MainWindow() as this =
    inherit HostWindow()

    do
        base.Title <- "z3.fm - Music Search/Download"
        base.Width <- 800.0
        base.Height <- 500.0
        base.Icon <- EmbeddedAssets.createWindowIcon ()
        this.Content <- Views.main ()

type App() =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(Themes.Fluent.FluentTheme())
        this.RequestedThemeVariant <- Styling.ThemeVariant.Dark
        this.Styles.Load "avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml"

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime as desktop ->
            desktop.MainWindow <- MainWindow()
            printfn "App running..."
        | _ -> ()

let app =
    AppBuilder
        .Configure<App>()
        .UsePlatformDetect()
        .StartWithClassicDesktopLifetime([||])
