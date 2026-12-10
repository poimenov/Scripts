#if INTERACTIVE

#r "nuget: Avalonia, 11.3.13"
#r "nuget: Avalonia.Desktop, 11.3.13"
#r "nuget: Avalonia.Themes.Fluent, 11.3.13"
#r "nuget: Avalonia.FuncUI, 1.5.2"
#r "nuget: FluentIcons.Avalonia, 2.0.321"
#r "nuget: LibVLCSharp"
#r "nuget: VideoLAN.LibVLC.Windows"
#r "nuget: RadioBrowser"
#r "nuget: AsyncImageLoader.Avalonia, 3.7.0"
#r "nuget: PSC.CSharp.Library.CountryData"
#r "nuget: Svg.Controls.Avalonia, 11.3.9.5"
#r "nuget: Tmds.DBus.Protocol, 0.92.0"

#endif

open System
open System.IO
open System.Net.Http
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Hosts
open Avalonia.Layout
open Avalonia.Threading
open Avalonia.VisualTree
open FluentIcons.Avalonia
open System.Collections.ObjectModel
open Avalonia.Input
open FSharp.Control
open AsyncImageLoader
open LibVLCSharp.Shared
open RadioBrowser
open RadioBrowser.Models
open Avalonia.Media.Imaging
open Avalonia.Media
open Avalonia.Controls.Templates
open Avalonia.Styling
open FluentIcons.Common
open PSC.CSharp.Library.CountryData
open Avalonia.Svg
open System.Diagnostics
open System.Runtime.InteropServices
open System.Text.Json
open System.Threading
open Avalonia.Controls.Primitives

[<Serializable>]
type public Station
    (
        id: Guid,
        name: string,
        url: Uri,
        imageUrl: string,
        countryCode: string,
        languages: string,
        tags: string,
        codec: string,
        bitrate: string,
        isFavorite: bool
    ) =
    member val Id = id with get, set
    member val Name = name with get, set
    member val Url = url with get, set
    member val ImageUrl = imageUrl with get, set
    member val CountryCode = countryCode with get, set
    member val Languages = languages with get, set
    member val Tags = tags with get, set
    member val Codec = codec with get, set
    member val Bitrate = bitrate with get, set
    member val IsFavorite = isFavorite with get, set

type Platform =
    | Windows
    | Linux
    | MacOS
    | Unknown

[<AutoOpen>]
module SymbolIcon =
    open Avalonia.FuncUI.Types
    open Avalonia.FuncUI.Builder

    let create (attrs: IAttr<SymbolIcon> list) : IView<SymbolIcon> = ViewBuilder.Create<SymbolIcon> attrs

    type SymbolIcon with
        static member symbol<'t when 't :> SymbolIcon>(value: Symbol) : IAttr<'t> =
            AttrBuilder<'t>
                .CreateProperty<Symbol>(SymbolIcon.SymbolProperty, value, ValueNone)

        static member iconVariant<'t when 't :> SymbolIcon>(value: IconVariant) : IAttr<'t> =
            AttrBuilder<'t>
                .CreateProperty<IconVariant>(SymbolIcon.IconVariantProperty, value, ValueNone)

[<AutoOpen>]
module AutoCompleteBox =
    open Avalonia.FuncUI.Types
    open Avalonia.FuncUI.Builder
    open System.Collections

    let create (attrs: IAttr<AutoCompleteBox> list) : IView<AutoCompleteBox> =
        ViewBuilder.Create<AutoCompleteBox> attrs

    type AutoCompleteBox with
        static member itemsSource<'t when 't :> AutoCompleteBox>(value: IEnumerable) : IAttr<'t> =
            AttrBuilder<'t>
                .CreateProperty<IEnumerable>(AutoCompleteBox.ItemsSourceProperty, value, ValueNone)

module EmbeddedAssets =
    let defaultRadioSvg =
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="64" height="64">
  <rect x="6" y="18" width="52" height="38" rx="6" fill="#2D323B" stroke="#7A869A" stroke-width="3"/>
  <line x1="16" y1="18" x2="48" y2="6" stroke="#7A869A" stroke-width="3" stroke-linecap="round"/>
  <circle cx="22" cy="37" r="10" fill="#1E2229" stroke="#4C9AFF" stroke-width="3"/>
  <circle cx="22" cy="37" r="3" fill="#4C9AFF"/>
  <rect x="38" y="28" width="14" height="5" rx="2" fill="#4C9AFF"/>
  <line x1="38" y1="39" x2="52" y2="39" stroke="#7A869A" stroke-width="2.5" stroke-linecap="round"/>
  <line x1="38" y1="45" x2="52" y2="45" stroke="#7A869A" stroke-width="2.5" stroke-linecap="round"/>
</svg>"""

    let createDefaultRadioImage () : IImage =
        let svgImage = new SvgImage()
        svgImage.Source <- SvgSource.LoadFromSvg defaultRadioSvg
        svgImage :> IImage

    let createWindowIcon () : WindowIcon =
        let iconPath = Path.Combine(__SOURCE_DIRECTORY__, "img", "Fsharp_logo.png")
        if File.Exists iconPath then
            new WindowIcon(new Bitmap(iconPath))
        else
            let svgImage = createDefaultRadioImage ()
            let rtb = new RenderTargetBitmap(PixelSize(64, 64), Vector(96.0, 96.0))
            use ctx = rtb.CreateDrawingContext()
            svgImage.Draw(ctx, Rect(0.0, 0.0, 64.0, 64.0), Rect(0.0, 0.0, 64.0, 64.0))
            new WindowIcon(rtb)

module Services =
    let client = lazy (new RadioBrowserClient())
    let httpClient = lazy (new HttpClient(Timeout = TimeSpan.FromSeconds(5.0)))

    let libVlc =
        lazy
            (Core.Initialize()
             let vlcArgs =
                 if RuntimeInformation.IsOSPlatform OSPlatform.Linux then
                     [| "--network-caching=3000"; "--aout=alsa,pulse" |]
                 else
                     [| "--network-caching=3000" |]
             new LibVLC(vlcArgs))

    let countryHelper = lazy (new CountryHelper())
    let defaultRadioImg = lazy (EmbeddedAssets.createDefaultRadioImage ())

    let imageCache = Collections.Concurrent.ConcurrentDictionary<string, IImage>()
    let flagCache = Collections.Concurrent.ConcurrentDictionary<string, IImage>()

[<AbstractClass; Sealed>]
type Views =

    static member main() =
        Component(fun ctx ->
            let items = ctx.useState<ObservableCollection<Station>> (ObservableCollection())
            let favItems = ctx.useState<ObservableCollection<Station>> (ObservableCollection())

            let countries =
                ctx.useState<ObservableCollection<NameAndCount>> (ObservableCollection())

            let selectedItem = ctx.useState<Option<Station>> None
            let selectedCountry = ctx.useState<Option<NameAndCount>> None
            let playEnabled = ctx.useState false
            let isPlaying = ctx.useState false
            let isStartingPlay = ctx.useState false
            let searchText = ctx.useState ""
            let selectedTag = ctx.useState ""
            let nowPlaying = ctx.useState<string option> None
            let volume = ctx.useState 50
            let isLoading = ctx.useState false

            let scrollEnabledRef: bool ref = ref true
            let isLoadingRef: bool ref = ref false
            let searchVersionRef: int ref = ref 0
            let playRequestVersionRef: int ref = ref 0
            let isPlayingRef: bool ref = ref false
            let currentMediaRef: Media option ref = ref None
            let trackedMediasRef: Media list ref = ref []
            let metaSubscriptionsRef: IDisposable list ref = ref []
            let scrollHookedRef: bool ref = ref false
            let playLock = obj ()

            let client = Services.client.Value
            let libVlc = Services.libVlc.Value
            let countryHelper = Services.countryHelper.Value
            let defaultRadioImg = Services.defaultRadioImg.Value

            let chunk = 100u

            let setLoadingState (loading: bool) =
                isLoadingRef.Value <- loading
                isLoading.Set loading

            let setPlayingState (playing: bool) =
                isPlayingRef.Value <- playing
                isPlaying.Set playing

            let getPlatform =
                if RuntimeInformation.IsOSPlatform OSPlatform.Windows then
                    Windows
                elif RuntimeInformation.IsOSPlatform OSPlatform.Linux then
                    Linux
                elif RuntimeInformation.IsOSPlatform OSPlatform.OSX then
                    MacOS
                else
                    Unknown

            let openUrl (url: string) =
                try
                    match getPlatform with
                    | Linux ->
                        let psi = new ProcessStartInfo("xdg-open", url)
                        psi.UseShellExecute <- false
                        psi.RedirectStandardOutput <- true
                        psi.RedirectStandardError <- true
                        Process.Start(psi) |> ignore
                    | MacOS ->
                        let psi = new ProcessStartInfo("open", url)
                        psi.UseShellExecute <- false
                        Process.Start(psi) |> ignore
                    | _ ->
                        let psi = new ProcessStartInfo(url)
                        psi.UseShellExecute <- true
                        Process.Start(psi) |> ignore
                with _ ->
                    if getPlatform = Windows then
                        let psi = new ProcessStartInfo("cmd", $"/c start \"\" \"{url}\"")
                        psi.UseShellExecute <- false
                        Process.Start(psi) |> ignore

            let searchInYoutube (searchText: string option) =
                match searchText with
                | None -> ()
                | Some s ->
                    openUrl (
                        "https://www.youtube.com/results?search_query="
                        + System.Web.HttpUtility.UrlEncode s
                    )

            let convert (item: StationInfo, isFavorite: bool) =
                let imageUrl =
                    if item.Favicon <> null then
                        item.Favicon.AbsoluteUri
                    else
                        null

                let languages =
                    if item.Language <> null then
                        item.Language |> String.concat ", "
                    else
                        ""

                let tags =
                    if item.Tags <> null then
                        item.Tags |> String.concat ", "
                    else
                        ""

                new Station(
                    item.StationUuid,
                    item.Name,
                    item.Url,
                    imageUrl,
                    item.CountryCode,
                    languages,
                    tags,
                    item.Codec.ToString(),
                    item.Bitrate.ToString(),
                    isFavorite
                )

            let favoritesPath = Path.Combine(__SOURCE_DIRECTORY__, "favorites.json")
            let countriesPath = Path.Combine(__SOURCE_DIRECTORY__, "countries.json")

            let getFavStations =
                async {
                    if File.Exists favoritesPath then
                        let! jsonFavorites = File.ReadAllTextAsync favoritesPath |> Async.AwaitTask
                        let favorites = JsonSerializer.Deserialize<Station list> jsonFavorites
                        return favorites
                    else
                        return []
                }

            let getCountries =
                async {
                    if File.Exists countriesPath then
                        let! jsonCountries = File.ReadAllTextAsync countriesPath |> Async.AwaitTask
                        let countries = JsonSerializer.Deserialize<NameAndCount list> jsonCountries
                        return countries |> List.toSeq
                    else
                        let! countryCodes = client.Lists.GetCountriesCodesAsync() |> Async.AwaitTask

                        let codes =
                            countryHelper.GetCountryData()
                            |> Seq.map (fun x -> x.CountryShortCode)
                            |> Set.ofSeq

                        let result =
                            countryCodes
                            |> Seq.filter (fun x -> codes.Contains x.Name)
                            |> Seq.sortByDescending (fun x -> x.Stationcount)

                        let empty = new NameAndCount()
                        empty.Name <- ""
                        empty.Stationcount <- 0u
                        return result |> Seq.insertAt 0 empty
                }

            let resolveDirectStreamUrl (uri: Uri) =
                async {
                    try
                        let lower = uri.AbsoluteUri.ToLowerInvariant()
                        if lower.EndsWith(".m3u") || lower.EndsWith(".m3u8") || lower.EndsWith(".pls") then
                            let! content = Services.httpClient.Value.GetStringAsync(uri) |> Async.AwaitTask
                            let lines =
                                content.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
                                |> Array.map (fun l -> l.Trim())

                            if lower.EndsWith(".pls") then
                                let fileLine =
                                    lines
                                    |> Array.tryFind (fun l -> l.StartsWith("File1=", StringComparison.OrdinalIgnoreCase))
                                match fileLine with
                                | Some line ->
                                    let target = line.Substring(6).Trim()
                                    let mutable parsed = null
                                    if Uri.TryCreate(target, UriKind.Absolute, &parsed) then
                                        return parsed
                                    else
                                        return uri
                                | None -> return uri
                            else
                                let streamLine =
                                    lines
                                    |> Array.tryFind (fun l ->
                                        not (l.StartsWith("#"))
                                        && (l.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                            || l.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                                match streamLine with
                                | Some line ->
                                    let mutable parsed = null
                                    if Uri.TryCreate(line, UriKind.Absolute, &parsed) then
                                        return parsed
                                    else
                                        return uri
                                | None -> return uri
                        else
                            return uri
                    with _ ->
                        return uri
                }

            let updateNowPlayingFromMedia (m: Media) =
                try
                    if m <> null then
                        let np = m.Meta MetadataType.NowPlaying
                        let artist = m.Meta MetadataType.Artist
                        let title = m.Meta MetadataType.Title
                        let stationName =
                            match selectedItem.Current with
                            | Some s -> s.Name.Trim()
                            | None -> ""

                        let candidate =
                            if not (String.IsNullOrWhiteSpace np) then
                                Some(np.Trim())
                            elif not (String.IsNullOrWhiteSpace artist) && not (String.IsNullOrWhiteSpace title) then
                                Some($"{artist.Trim()} - {title.Trim()}")
                            elif not (String.IsNullOrWhiteSpace title) then
                                let t = title.Trim()
                                if not (String.Equals(t, stationName, StringComparison.OrdinalIgnoreCase))
                                   && (t.Contains(" - ") || t.Contains(" – "))
                                then
                                    Some t
                                else
                                    None
                            else
                                None

                        match candidate with
                        | Some trackText when nowPlaying.Current <> Some trackText ->
                            Dispatcher.UIThread.Post(fun () -> nowPlaying.Set(Some trackText))
                        | _ -> ()
                with _ -> ()

            let rec attachMediaHandlers (media: Media) =
                if media <> null then
                    let alreadyTracked =
                        trackedMediasRef.Value
                        |> List.exists (fun x -> obj.ReferenceEquals(x, media))

                    if not alreadyTracked then
                        trackedMediasRef.Value <- media :: trackedMediasRef.Value

                        let metaSub =
                            media.MetaChanged.Subscribe(fun e ->
                                if e.MetadataType = MetadataType.NowPlaying
                                   || e.MetadataType = MetadataType.Title
                                   || e.MetadataType = MetadataType.Artist
                                then
                                    updateNowPlayingFromMedia media
                                    let v = media.Meta e.MetadataType
                                    if not (String.IsNullOrWhiteSpace v) then
                                        printfn $"{e.MetadataType}: {v}")

                        let subItemSub =
                            media.SubItemAdded.Subscribe(fun e ->
                                if e.SubItem <> null then
                                    attachMediaHandlers e.SubItem)

                        metaSubscriptionsRef.Value <- metaSub :: subItemSub :: metaSubscriptionsRef.Value

                        try
                            for i in 0 .. media.SubItems.Count - 1 do
                                attachMediaHandlers (media.SubItems.Item(i))
                        with _ -> ()

                        updateNowPlayingFromMedia media

            let releaseMedia () =
                for sub in metaSubscriptionsRef.Value do
                    try
                        sub.Dispose()
                    with _ -> ()
                metaSubscriptionsRef.Value <- []
                trackedMediasRef.Value <- []

                match currentMediaRef.Value with
                | Some m ->
                    currentMediaRef.Value <- None
                    try
                        m.Dispose()
                    with _ -> ()
                | None -> ()

            let player =
                ctx.useState (
                    let _player = new MediaPlayer(libVlc)
                    _player.Volume <- volume.Current

                    _player.MediaChanged.Add(fun e ->
                        if e.Media <> null then
                            attachMediaHandlers e.Media)

                    _player.EncounteredError.Add(fun _ ->
                        printfn "EncounteredError"
                        Dispatcher.UIThread.Post(fun () ->
                            setPlayingState false
                            isStartingPlay.Set false
                            playEnabled.Set(selectedItem.Current.IsSome)))

                    _player.Playing.Add(fun _ ->
                        if _player.Media <> null then
                            attachMediaHandlers _player.Media
                        Dispatcher.UIThread.Post(fun () ->
                            setPlayingState true
                            isStartingPlay.Set false
                            playEnabled.Set true))

                    _player.Stopped.Add(fun _ ->
                        Dispatcher.UIThread.Post(fun () ->
                            setPlayingState false
                            isStartingPlay.Set false
                            playEnabled.Set(selectedItem.Current.IsSome)))

                    _player)

            let stopAndReleasePlayer () =
                lock playLock (fun () ->
                    try
                        player.Current.Stop()
                    with _ -> ()
                    releaseMedia ())

            let isStationFavorite (item: Station) =
                favItems.Current |> Seq.exists (fun x -> x.Id = item.Id)

            let isOptionStationFavorite (item: Option<Station>) =
                match item with
                | None -> false
                | Some item -> isStationFavorite item

            let hasActiveFilters () =
                let hasName = not (String.IsNullOrWhiteSpace searchText.Current)
                let hasTag = not (String.IsNullOrWhiteSpace selectedTag.Current)
                let hasCountry =
                    selectedCountry.Current.IsSome
                    && selectedCountry.Current.Value.Stationcount > 0u
                hasName || hasTag || hasCountry

            let getSearchOptions (offset: uint32) =
                let opt = new AdvancedSearchOptions()
                opt.Limit <- chunk
                opt.Offset <- Nullable.op_Implicit offset
                opt.Order <- "votes"
                opt.Reverse <- Nullable.op_Implicit true

                if not (String.IsNullOrWhiteSpace searchText.Current) then
                    opt.Name <- searchText.Current

                if not (String.IsNullOrWhiteSpace selectedTag.Current) then
                    opt.TagList <- selectedTag.Current
                    opt.TagExact <- true

                if
                    selectedCountry.Current.IsSome
                    && selectedCountry.Current.Value.Stationcount > 0u
                then
                    let country =
                        countryHelper.GetCountryByCode selectedCountry.Current.Value.Name

                    opt.Country <- country.CountryName

                opt

            let fetchStationsPage (offset: uint32, clearBeforeAdd: bool) =
                async {
                    let requestVersion =
                        if clearBeforeAdd then
                            searchVersionRef.Value <- searchVersionRef.Value + 1
                            searchVersionRef.Value
                        else
                            searchVersionRef.Value

                    Dispatcher.UIThread.Post(fun () ->
                        setLoadingState true
                        if clearBeforeAdd then
                            scrollEnabledRef.Value <- true
                            if not isPlayingRef.Value && not isStartingPlay.Current then
                                playEnabled.Set(selectedItem.Current.IsSome)
                            items.Current.Clear())

                    try
                        let! results =
                            if not (hasActiveFilters ()) && offset = 0u then
                                client.Stations.GetByVotesAsync chunk |> Async.AwaitTask
                            else
                                let options = getSearchOptions offset
                                client.Search.AdvancedAsync options |> Async.AwaitTask

                        Dispatcher.UIThread.Post(fun () ->
                            if requestVersion = searchVersionRef.Value then
                                results
                                |> Seq.iter (fun x ->
                                    let item = convert (x, false)
                                    item.IsFavorite <- isStationFavorite item
                                    items.Current.Add item)

                                if results |> Seq.length < Convert.ToInt32 chunk then
                                    scrollEnabledRef.Value <- false

                                setLoadingState false)
                    with ex ->
                        printfn "fetchStationsPage: %A" ex
                        Dispatcher.UIThread.Post(fun () ->
                            if requestVersion = searchVersionRef.Value then
                                setLoadingState false)
                }

            let doSearch = fetchStationsPage (0u, true)

            ctx.useEffect (
                handler =
                    (fun _ ->
                        let metaTimer =
                            DispatcherTimer.Run(
                                Func<bool>(fun () ->
                                    if player.Current.IsPlaying && player.Current.Media <> null then
                                        updateNowPlayingFromMedia player.Current.Media
                                    true),
                                TimeSpan.FromSeconds(1.0)
                            )

                        ctx.control.Unloaded.Add(fun _ ->
                            metaTimer.Dispose()
                            try
                                let favText =
                                    favItems.Current |> Seq.toList |> JsonSerializer.Serialize<Station list>
                                File.WriteAllText(favoritesPath, favText)

                                if countries.Current.Count > 0 then
                                    let countriesText =
                                        countries.Current |> Seq.toList |> JsonSerializer.Serialize<NameAndCount list>
                                    File.WriteAllText(countriesPath, countriesText)
                            with ex ->
                                printfn "Save state error: %A" ex

                            stopAndReleasePlayer ()
                            player.Current.Dispose()
                            if Services.libVlc.IsValueCreated then
                                Services.libVlc.Value.Dispose())

                        Async.StartWithContinuations(
                            getFavStations,
                            (fun stations ->
                                Dispatcher.UIThread.Post(fun () ->
                                    stations |> Seq.iter (fun x -> favItems.Current.Add x))

                                fetchStationsPage (0u, true) |> Async.Start),
                            (fun ex ->
                                printfn "getFavStations: %A" ex
                                fetchStationsPage (0u, true) |> Async.Start),
                            (fun _ -> ())
                        )

                        Async.StartWithContinuations(
                            getCountries,
                            (fun _countries ->
                                Dispatcher.UIThread.Post(fun () ->
                                    _countries |> Seq.iter (fun x -> countries.Current.Add x))),
                            (fun ex -> printfn "getCountries: %A" ex),
                            (fun _ -> ())
                        )),
                triggers = [ EffectTrigger.AfterInit ]
            )

            let play =
                async {
                    match selectedItem.Current with
                    | None -> ()
                    | Some track ->
                        playRequestVersionRef.Value <- playRequestVersionRef.Value + 1
                        let reqVer = playRequestVersionRef.Value

                        Dispatcher.UIThread.Post(fun () ->
                            isStartingPlay.Set true
                            playEnabled.Set false
                            nowPlaying.Set None)

                        try
                            let! streamUri = resolveDirectStreamUrl track.Url

                            if reqVer = playRequestVersionRef.Value then
                                let started =
                                    lock playLock (fun () ->
                                        try
                                            player.Current.Stop()
                                        with _ -> ()

                                        releaseMedia ()

                                        let media = new Media(libVlc, streamUri)
                                        currentMediaRef.Value <- Some media
                                        attachMediaHandlers media
                                        player.Current.Play media)

                                printfn "Playing Url: %A (started=%b)" streamUri started

                                if not started then
                                    Dispatcher.UIThread.Post(fun () ->
                                        isStartingPlay.Set false
                                        playEnabled.Set true)
                        with ex ->
                            printfn "Play error: %A" ex
                            Dispatcher.UIThread.Post(fun () ->
                                isStartingPlay.Set false
                                playEnabled.Set true)
                }

            let playStop =
                async {
                    if isPlayingRef.Value || isStartingPlay.Current || player.Current.IsPlaying then
                        playRequestVersionRef.Value <- playRequestVersionRef.Value + 1
                        Dispatcher.UIThread.Post(fun () ->
                            isStartingPlay.Set false
                            setPlayingState false
                            playEnabled.Set false
                            nowPlaying.Set None)
                        stopAndReleasePlayer ()
                        Dispatcher.UIThread.Post(fun () ->
                            playEnabled.Set(selectedItem.Current.IsSome))
                    else
                        do! play
                }

            let getSvgImageBycountryCode (countryCode: string) =
                let key = if String.IsNullOrEmpty countryCode then "" else countryCode.ToUpperInvariant()
                Services.flagCache.GetOrAdd(
                    key,
                    fun code ->
                        let svgStart =
                            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" id=\"flag-icons-ad\" viewBox=\"0 0 640 480\">"
                        let svgEnd = "</svg>"
                        let xml =
                            if not (String.IsNullOrEmpty code) then
                                svgStart
                                + countryHelper.GetFlagByCountryCode(code, SVGImages.FlagType.Wide)
                                + svgEnd
                            else
                                svgStart + svgEnd

                        let svgImage = new SvgImage()
                        try
                            svgImage.Source <- SvgSource.LoadFromSvg xml
                        with ex ->
                            printfn "countryCode = '%A' getSvgImageBycountryCode: %A" code ex
                        svgImage :> IImage
                )

            let getItem (item: Station, textWidth: double) =
                let cachedImg =
                    if String.IsNullOrWhiteSpace item.ImageUrl then
                        Some defaultRadioImg
                    else
                        match Services.imageCache.TryGetValue(item.ImageUrl) with
                        | true, img -> Some img
                        | false, _ -> None

                let svgImage = getSvgImageBycountryCode item.CountryCode

                let countryName =
                    if not (String.IsNullOrEmpty item.CountryCode) then
                        try
                            countryHelper.GetCountryByCode(item.CountryCode).CountryName
                        with _ ->
                            item.CountryCode
                    else
                        String.Empty

                Border.create
                    [ Border.padding 5.
                      Border.margin 0.
                      Border.child (
                          StackPanel.create
                              [ StackPanel.orientation Orientation.Horizontal
                                StackPanel.horizontalAlignment HorizontalAlignment.Stretch
                                StackPanel.useLayoutRounding true
                                StackPanel.children
                                    [ Image.create
                                          [ Image.width 60
                                            Image.height 60
                                            match cachedImg with
                                            | Some img -> Image.source img
                                            | None ->
                                                Image.source defaultRadioImg
                                                Image.init (fun (x: Image) ->
                                                    let url = item.ImageUrl
                                                    let loadAsync =
                                                        async {
                                                            let! image = ImageLoader.AsyncImageLoader.ProvideImageAsync url |> Async.AwaitTask
                                                            if image <> null then
                                                                let iImg = image :> IImage
                                                                Services.imageCache.[url] <- iImg
                                                                return iImg
                                                            else
                                                                return defaultRadioImg
                                                        }
                                                    Async.StartWithContinuations(
                                                        loadAsync,
                                                        (fun b -> Dispatcher.UIThread.Post(fun () -> x.Source <- b)),
                                                        (fun _ -> ()),
                                                        (fun _ -> ())
                                                    )) ]
                                      StackPanel.create
                                          [ StackPanel.orientation Orientation.Vertical
                                            StackPanel.margin 5
                                            StackPanel.children
                                                [ TextBlock.create
                                                      [ TextBlock.text item.Name
                                                        TextBlock.fontSize 16.0
                                                        TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                        TextBlock.textWrapping TextWrapping.NoWrap
                                                        TextBlock.width textWidth
                                                        TextBlock.fontWeight FontWeight.Bold ]
                                                  StackPanel.create
                                                      [ StackPanel.orientation Orientation.Horizontal
                                                        StackPanel.children
                                                            [ Image.create
                                                                  [ Image.source svgImage
                                                                    Image.tip countryName
                                                                    Image.verticalAlignment VerticalAlignment.Center
                                                                    Image.margin (2, 0, 6, 0)
                                                                    Image.width 22
                                                                    Image.height 16 ]
                                                              SymbolIcon.create
                                                                  [ SymbolIcon.symbol Symbol.Star
                                                                    SymbolIcon.width 20
                                                                    SymbolIcon.height 20
                                                                    SymbolIcon.margin (2, 0, 2, 0)
                                                                    SymbolIcon.iconVariant (
                                                                        if isStationFavorite item then
                                                                            IconVariant.Filled
                                                                        else
                                                                            IconVariant.Regular
                                                                    ) ]
                                                              TextBlock.create
                                                                  [ TextBlock.text
                                                                        $"{item.Codec} : {item.Bitrate} kbps {item.Languages}"
                                                                    TextBlock.textTrimming
                                                                        TextTrimming.CharacterEllipsis
                                                                    TextBlock.textWrapping TextWrapping.NoWrap
                                                                    TextBlock.verticalAlignment VerticalAlignment.Center
                                                                    TextBlock.width (textWidth - 50.0)
                                                                    TextBlock.fontSize 14.0 ] ] ]
                                                  TextBlock.create
                                                      [ TextBlock.text item.Tags
                                                        TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                        TextBlock.textWrapping TextWrapping.NoWrap
                                                        TextBlock.width textWidth
                                                        TextBlock.fontSize 12.0 ] ] ] ] ]
                      ) ]

            let getSelectedItem (item: Option<Station>) =
                match item with
                | None ->
                    Border.create
                        [ Border.child (TextBlock.create [ TextBlock.margin 20; TextBlock.text "No station selected" ]) ]
                | Some track -> getItem (track, 564.0)

            let getCountryItem (item: NameAndCount) =
                let count =
                    if item.Stationcount = 0u then
                        ""
                    else
                        item.Stationcount.ToString()

                let emptyCountry = new Country()
                emptyCountry.CountryName <- String.Empty
                emptyCountry.CountryFlag <- countryHelper.GetFlagByCountryCode("ru", SVGImages.FlagType.Square)
                emptyCountry.CountryShortCode <- String.Empty

                let country =
                    if item.Stationcount <> 0u then
                        countryHelper.GetCountryByCode item.Name
                    else
                        emptyCountry

                let svgImage = getSvgImageBycountryCode item.Name

                StackPanel.create
                    [ StackPanel.orientation Orientation.Horizontal
                      StackPanel.children
                          [ Image.create
                                [ Image.source svgImage
                                  Image.margin (2, 0, 6, 0)
                                  Image.width 22
                                  Image.height 16 ]
                            TextBlock.create
                                [ TextBlock.text country.CountryName
                                  TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                  TextBlock.textWrapping TextWrapping.NoWrap
                                  TextBlock.width 240 ]
                            TextBlock.create
                                [ TextBlock.text (count)
                                  TextBlock.width 50
                                  TextBlock.textAlignment TextAlignment.Right ] ] ]

            let getSearchPanel =
                Grid.create
                    [ Grid.row 0
                      Grid.columnDefinitions "371, 185, *, Auto"
                      Grid.children
                          [ ComboBox.create
                                [ Grid.column 0
                                  ComboBox.horizontalAlignment HorizontalAlignment.Stretch
                                  ComboBox.verticalAlignment VerticalAlignment.Stretch
                                  ComboBox.margin 4
                                  ComboBox.dataItems countries.Current
                                  ComboBox.itemTemplate (
                                      DataTemplateView<_>.create (fun (data: NameAndCount) -> getCountryItem data)
                                  )
                                  ComboBox.onSelectedItemChanged (fun item ->
                                      (match box item with
                                       | null -> None
                                       | :? NameAndCount as i -> Some i
                                       | _ -> failwith "Something went horribly wrong!")
                                      |> selectedCountry.Set) ]
                            create
                                [ Grid.column 1
                                  AutoCompleteBox.margin (1, 4, 4, 4)
                                  AutoCompleteBox.verticalAlignment VerticalAlignment.Stretch
                                  AutoCompleteBox.filterMode AutoCompleteFilterMode.StartsWith
                                  AutoCompleteBox.minimumPopulationDelay (TimeSpan.FromMilliseconds 400.0)
                                  AutoCompleteBox.minimumPrefixLength 2
                                  AutoCompleteBox.width 185.0
                                  AutoCompleteBox.itemTemplate (
                                      DataTemplateView<_>.create (fun (data: NameAndCount) ->
                                          StackPanel.create
                                              [ StackPanel.orientation Orientation.Horizontal
                                                StackPanel.width 185
                                                StackPanel.children
                                                    [ TextBlock.create
                                                          [ TextBlock.text data.Name
                                                            TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                                            TextBlock.textWrapping TextWrapping.NoWrap
                                                            TextBlock.horizontalAlignment HorizontalAlignment.Stretch
                                                            TextBlock.tip data.Name
                                                            TextBlock.width 135 ]
                                                      TextBlock.create
                                                          [ TextBlock.text (data.Stationcount.ToString())
                                                            TextBlock.width 50
                                                            TextBlock.textAlignment TextAlignment.Right ] ] ])
                                  )
                                  AutoCompleteBox.asyncPopulator (
                                      Func<string, CancellationToken, Tasks.Task<Collections.Generic.IEnumerable<obj>>>(
                                          fun text token ->
                                              async {
                                                  let! result = client.Lists.GetTagsAsync(text) |> Async.AwaitTask
                                                  printfn $"Searching for tags: {text}, found {result |> Seq.length} tags"

                                                  return
                                                      result
                                                      |> Seq.sortByDescending (fun x -> x.Stationcount)
                                                      |> Seq.map (fun x -> x :> obj)
                                              }
                                              |> Async.StartAsTask
                                      )
                                  )
                                  AutoCompleteBox.valueMemberBinding (Data.Binding "Name")
                                  AutoCompleteBox.onSelectedItemChanged (fun item ->
                                      match item with
                                      | null -> selectedTag.Set ""
                                      | :? NameAndCount as tagItem ->
                                          printfn $"selectedTag = {tagItem.Name}"
                                          selectedTag.Set tagItem.Name
                                      | _ -> failwith "Something went horribly wrong!")
                                  AutoCompleteBox.watermark "Station Tag" ]
                            TextBox.create
                                [ Grid.column 2
                                  TextBox.margin (1, 4, 1, 4)
                                  TextBox.watermark "Station Name"
                                  TextBox.horizontalAlignment HorizontalAlignment.Stretch
                                  TextBox.verticalAlignment VerticalAlignment.Stretch
                                  TextBox.onKeyDown (fun e ->
                                      if e.Key = Key.Enter then
                                          if not isLoading.Current then
                                              Async.Start doSearch)
                                  TextBox.onTextChanged (fun e ->
                                      let trimmed = if isNull e then "" else e.Trim()
                                      searchText.Set trimmed) ]
                            Button.create
                                [ Grid.column 3
                                  Button.margin 4
                                  Button.content (
                                      SymbolIcon.create
                                          [ SymbolIcon.width 24
                                            SymbolIcon.height 24
                                            SymbolIcon.symbol Symbol.Search ]
                                  )
                                  ToolTip.tip "Search"
                                  Button.isEnabled (not isLoading.Current)
                                  Button.onClick (fun e ->
                                      let button = e.Source :?> Button
                                      let grid = button.Parent :?> Grid

                                      let textBox =
                                          grid.Children |> Seq.filter (fun c -> c :? TextBox) |> Seq.head :?> TextBox

                                      let trimmed = if isNull textBox.Text then "" else textBox.Text.Trim()
                                      searchText.Set trimmed
                                      Async.Start doSearch) ] ] ]

            let getStationsListBox (source: ObservableCollection<Station>, enableInfiniteScroll: bool) =
                ListBox.create
                    [ Grid.row 1
                      ListBox.background (SolidColorBrush Colors.Transparent)
                      ListBox.dataItems source
                      if enableInfiniteScroll then
                          ListBox.init (fun (lb: ListBox) ->
                              let attachScroll () =
                                  if not scrollHookedRef.Value then
                                      let scrollViewer = lb.FindDescendantOfType<ScrollViewer>()
                                      if scrollViewer <> null then
                                          scrollHookedRef.Value <- true
                                          scrollViewer.ScrollChanged.Add(fun _ ->
                                              let _offset = scrollViewer.Offset.Y
                                              let _maxOffset = scrollViewer.Extent.Height - scrollViewer.Viewport.Height

                                              if
                                                  _maxOffset > 0.0
                                                  && (_maxOffset - _offset) < 80.0
                                                  && scrollEnabledRef.Value
                                                  && not isLoadingRef.Value
                                              then
                                                  fetchStationsPage (uint32 items.Current.Count, false) |> Async.Start)

                              lb.Loaded.Add(fun _ -> attachScroll ())
                              lb.TemplateApplied.Add(fun _ -> Dispatcher.UIThread.Post(attachScroll)))
                      ListBox.itemsPanel (FuncTemplate<Panel>(fun () -> WrapPanel()))
                      ListBox.onSelectedItemChanged (fun item ->
                          let nextStation =
                              match box item with
                              | null -> None
                              | :? Station as i -> Some i
                              | _ -> failwith "Something went horribly wrong!"

                          selectedItem.Set nextStation

                          if isPlayingRef.Value || isStartingPlay.Current || player.Current.IsPlaying then
                              Async.Start playStop
                          else
                              playEnabled.Set nextStation.IsSome)
                      ListBox.itemTemplate (DataTemplateView<_>.create (fun (data: Station) -> getItem (data, 270.0)))
                      ListBox.margin 4 ]

            let addRemoveFavorite (item: Station) =
                if isStationFavorite item then
                    let itemToRemove = favItems.Current |> Seq.find (fun x -> x.Id = item.Id)
                    itemToRemove.IsFavorite <- false
                    favItems.Current.Remove itemToRemove |> ignore
                    item.IsFavorite <- false
                else
                    item.IsFavorite <- true
                    favItems.Current.Add item

                items.Current
                |> Seq.filter (fun x -> x.Id = item.Id)
                |> Seq.iter (fun x -> x.IsFavorite <- item.IsFavorite)

                selectedItem.Set(Some item)

            let getAddToFavoriteBtnEnabled (item: Option<Station>) =
                match item with
                | Some _ -> true
                | None -> false

            let showStopIcon = isPlaying.Current || isStartingPlay.Current

            let getPlayerPanel =
                Border.create
                    [ Grid.row 2
                      Border.padding 5.
                      Border.borderBrush "Gray"
                      Border.borderThickness (0.0, 1.0, 0.0, 0.0)
                      Border.margin 0.
                      Border.child (
                          Grid.create
                              [ Grid.columnDefinitions "*, Auto, Auto, Auto, Auto"
                                Grid.children
                                    [ Panel.create
                                          [ Grid.column 0
                                            Panel.height 70
                                            Panel.horizontalAlignment HorizontalAlignment.Left
                                            Panel.dataContext selectedItem.Current
                                            Panel.children
                                                [ ContentControl.create
                                                      [ ContentControl.content selectedItem.Current
                                                        ContentControl.contentTemplate (
                                                            DataTemplateView<_>.create (fun (data: Option<Station>) ->
                                                                getSelectedItem data)
                                                        ) ] ] ]

                                      Button.create
                                          [ Grid.column 1
                                            Button.margin (4, 20, 4, 4)
                                            ToolTip.tip (
                                                match nowPlaying.Current with
                                                | None -> "Search in youtube"
                                                | Some s -> $"Search in youtube: {s}"
                                            )
                                            Button.onClick (fun _ -> searchInYoutube nowPlaying.Current)
                                            Button.content (
                                                SymbolIcon.create
                                                    [ SymbolIcon.width 24
                                                      SymbolIcon.height 24
                                                      SymbolIcon.symbol Symbol.VideoClip ]
                                            )
                                            Button.isEnabled (
                                                match nowPlaying.Current with
                                                | None -> false
                                                | Some s -> not (String.IsNullOrWhiteSpace(s))
                                            ) ]

                                      Button.create
                                          [ Grid.column 2
                                            Button.margin (4, 20, 4, 4)
                                            Button.isEnabled (getAddToFavoriteBtnEnabled selectedItem.Current)
                                            Button.onClick (fun _ ->
                                                match selectedItem.Current with
                                                | Some station -> addRemoveFavorite station
                                                | None -> ())
                                            Button.content (
                                                SymbolIcon.create
                                                    [ SymbolIcon.width 24
                                                      SymbolIcon.height 24
                                                      SymbolIcon.symbol Symbol.Star
                                                      ToolTip.tip (
                                                          if isOptionStationFavorite selectedItem.Current then
                                                              "Remove from favorites"
                                                          else
                                                              "Add to favorites"
                                                      )
                                                      SymbolIcon.iconVariant (
                                                          if isOptionStationFavorite selectedItem.Current then
                                                              IconVariant.Filled
                                                          else
                                                              IconVariant.Regular
                                                      ) ]
                                            ) ]

                                      Button.create
                                          [ Grid.column 3
                                            Button.margin (4, 20, 4, 4)
                                            Button.tip $"{volume.Current} %%"
                                            Button.content (
                                                SymbolIcon.create
                                                    [ SymbolIcon.width 24
                                                      SymbolIcon.height 24
                                                      SymbolIcon.symbol Symbol.Speaker2 ]
                                            )
                                            Button.flyout (
                                                Flyout.create
                                                    [ Flyout.placement PlacementMode.Top
                                                      Flyout.content (
                                                          Panel.create
                                                              [ Panel.width 50
                                                                Panel.height 200
                                                                Panel.children
                                                                    [ Slider.create
                                                                          [ Slider.orientation Orientation.Vertical
                                                                            Slider.height 200
                                                                            Slider.minimum 0.0
                                                                            Slider.maximum 100.0
                                                                            Slider.tickFrequency 10.0
                                                                            Slider.isSnapToTickEnabled true
                                                                            Slider.value volume.Current
                                                                            Slider.onValueChanged (fun v ->
                                                                                volume.Set(Convert.ToInt32 v)
                                                                                player.Current.Volume <- volume.Current)
                                                                            Slider.tickPlacement TickPlacement.Outside ] ] ]
                                                      ) ]
                                            ) ]

                                      Button.create
                                          [ Grid.column 4
                                            Button.margin (4, 20, 4, 4)
                                            Button.content (
                                                SymbolIcon.create
                                                    [ SymbolIcon.width 24
                                                      SymbolIcon.height 24
                                                      SymbolIcon.symbol (
                                                          if showStopIcon then Symbol.Stop else Symbol.Play
                                                      ) ]
                                            )
                                            ToolTip.tip (if showStopIcon then "Stop" else "Play")
                                            Button.isEnabled playEnabled.Current
                                            Button.onClick (fun _ -> Async.Start playStop) ] ] ]
                      ) ]

            let searchPageContent =
                Grid.create
                    [ Grid.rowDefinitions "Auto,*"
                      Grid.children [ getSearchPanel; getStationsListBox (items.Current, true) ] ]

            let getTabHeader (title: string, symbol: Symbol) =
                StackPanel.create
                    [ StackPanel.orientation Orientation.Horizontal
                      StackPanel.spacing 8.0
                      StackPanel.children
                          [ SymbolIcon.create
                                [ SymbolIcon.symbol symbol
                                  SymbolIcon.width 20.0
                                  SymbolIcon.height 20.0
                                  SymbolIcon.verticalAlignment VerticalAlignment.Center ]
                            TextBlock.create
                                [ TextBlock.verticalAlignment VerticalAlignment.Center
                                  TextBlock.text title ] ] ]

            let getTabPanel =
                TabControl.create
                    [ Grid.row 0
                      TabControl.tabStripPlacement Dock.Top
                      TabControl.viewItems
                          [ TabItem.create
                                [ TabItem.header (getTabHeader ("Search", Symbol.Search))
                                  TabItem.content searchPageContent ]
                            TabItem.create
                                [ TabItem.header (getTabHeader ("Favorites", Symbol.Star))
                                  TabItem.content (getStationsListBox (favItems.Current, false)) ] ] ]

            Grid.create [ Grid.rowDefinitions "*, Auto"; Grid.children [ getTabPanel; getPlayerPanel ] ])

type MainWindow() as this =
    inherit HostWindow()

    do
        let getListBoxItemStyle =
            let style = new Style(fun x -> x.OfType typeof<ListBoxItem>)
            style.Setters.Add(Setter(ListBoxItem.PaddingProperty, Thickness 2.0))
            style.Setters.Add(Setter(ListBoxItem.CornerRadiusProperty, CornerRadius 5.0))
            style.Setters.Add(Setter(ListBoxItem.MinWidthProperty, 185.0))
            style.Setters.Add(Setter(ListBoxItem.BorderBrushProperty, Brushes.Gray))
            style.Setters.Add(Setter(ListBoxItem.BorderThicknessProperty, Thickness 1.0))
            style.Setters.Add(Setter(ListBoxItem.MarginProperty, Thickness 2.0))
            style :> IStyle

        base.Title <- "Radio Browser"
        base.Width <- 780.0
        base.Height <- 575.0
        base.Icon <- EmbeddedAssets.createWindowIcon()
        base.Styles.Add getListBoxItemStyle
        this.Content <- Views.main ()

type App() =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(Themes.Fluent.FluentTheme())
        this.RequestedThemeVariant <- ThemeVariant.Dark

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
