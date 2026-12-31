using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Runtime;

static class MediaChecks
{
    public static void Run(string temp)
    {
        var source = Path.Combine(temp,"MediaSource");
        var output = Path.Combine(temp,"MediaProject");
        void Put(string relative, string text)
        {
            string path = Path.Combine(source,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,text);
        }

        Put("ProjectSettings/ProjectVersion.txt","m_EditorVersion: 2022.3");
        Put("Assets/Sound/UI/tap.wav","first");
        Put("Assets/Sound/Game/tap.wav","second");
        Put("Assets/Sound/Game/tap.wav.meta","guid: 55555555555555555555555555555555");
        Put("Assets/Movies/intro.mp4","clip");
        Put("Assets/Movies/intro.mp4.meta","guid: 66666666666666666666666666666666");
        Put("Assets/StreamingAssets/local/outro.avi","stream");
        Put("Assets/StreamingAssets/do-not-copy.dll","code");
        Put("Assets/StreamingAssets/skip.csv","private");
        Put("Assets/FrameworkVideoPlayer.cs","not executable source");
        Put("Assets/FrameworkVideoPlayer.cs.meta","guid: 77777777777777777777777777777777");
        Put("Assets/Scenes/Media.unity","""
            %YAML 1.1
            --- !u!1 &10
            GameObject:
              m_Name: Intro
            --- !u!4 &11
            Transform:
              m_GameObject: {fileID: 10}
              m_Father: {fileID: 0}
            --- !u!82 &12
            AudioSource:
              m_GameObject: {fileID: 10}
              m_audioClip: {fileID: 8300000, guid: 55555555555555555555555555555555, type: 3}
              Loop: 1
              m_Volume: 0.7
            --- !u!328 &13
            VideoPlayer:
              m_GameObject: {fileID: 10}
              m_VideoClip: {fileID: 32900000, guid: 66666666666666666666666666666666, type: 3}
              m_VideoSource: 0
              m_Url: https://example.invalid/stale.mp4
              m_PlayOnAwake: 0
              m_Looping: 1
              m_PlaybackSpeed: 1.5
              m_DirectAudioMutes: 01
            --- !u!1 &20
            GameObject:
              m_Name: Outro
            --- !u!4 &21
            Transform:
              m_GameObject: {fileID: 20}
              m_Father: {fileID: 0}
            --- !u!328 &22
            VideoPlayer:
              m_GameObject: {fileID: 20}
              m_VideoSource: 1
              m_Url: StreamingAssets/local/outro.avi
            --- !u!1 &30
            GameObject:
              m_Name: External
            --- !u!4 &31
            Transform:
              m_GameObject: {fileID: 30}
              m_Father: {fileID: 0}
            --- !u!328 &32
            VideoPlayer:
              m_GameObject: {fileID: 30}
              m_VideoSource: 1
              m_VideoClip: {fileID: 32900000, guid: 66666666666666666666666666666666, type: 3}
              m_Url: https://example.invalid/dont-copy.mp4
            --- !u!1 &40
            GameObject:
              m_Name: FrameWork
            --- !u!4 &41
            Transform:
              m_GameObject: {fileID: 40}
            --- !u!114 &42
            MonoBehaviour:
              m_GameObject: {fileID: 40}
              m_Script: {fileID: 11500000, guid: 77777777777777777777777777777777, type: 3}
              initialSource: local/outro.avi
              playOnAwake: 0
              loop: 1
              volume: 0.75
              playbackRate: 2
            """);
        var report = UnityProject.ConvertProject(source,output);
        if (report.Errors.Length != 0) throw new Exception(string.Join("\n",report.Errors));
        var db = ProjectDatabase.Open(output);
        var path = Path.Combine(output,"Assets","Scenes","Media.cgs");
        var scene = SceneFile.Load(path);
        GameObject Find(string name) => scene.Objects.Single(o => o.Name == name);
        if (Find("Intro").Get<AudioSourceComponent>() is not { File:"Assets/Sound/Game/tap.wav", Loop:true, Volume:.7f } ||
            Find("Intro").Get<VideoPlayerComponent>() is not
                { File:"Assets/Movies/intro.mp4", PlayOnStart:false, Loop:true, PlaybackRate:1.5f, Mute:true } ||
            Find("Outro").Get<VideoPlayerComponent>()?.File != "Assets/StreamingAssets/local/outro.avi" ||
            Find("External").Get<VideoPlayerComponent>()?.File != "" ||
            Find("FrameWork").Get<VideoPlayerComponent>() is not {File:"Assets/StreamingAssets/local/outro.avi",
                PlayOnStart:false,Loop:true,Volume:.75f,PlaybackRate:2} ||
            db.Items.Any(x => x.Extension is ".dll" or ".csv") ||
            File.ReadAllText(Path.Combine(output,"UnityImport.json")).Contains("example.invalid"))
            throw new Exception("Unsafe or missing Unity media mapping");
        if (ProjectAudit.Scan(scene,path,output,db.Items.ToArray()).Any(row=>row.Level==Finding.Error))
            throw new Exception("Imported media references do not resolve");
        var player = Path.Combine(temp,"MediaPlayer");
        VideoPlayerComponent.ExportVideos(scene,output,player);
        if (File.ReadAllText(VideoPlayerComponent.ResolveFile(player,"Assets/Movies/intro.mp4")!) != "clip" ||
            File.ReadAllText(VideoPlayerComponent.ResolveFile(player,"local/outro.avi")!) != "stream")
            throw new Exception("Missing exported videos");
        Console.WriteLine("PASS Unity media GUID / playback / streaming assets / local-only export");
    }
}
