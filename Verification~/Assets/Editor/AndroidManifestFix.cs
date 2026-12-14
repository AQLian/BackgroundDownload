#if UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor.Android;

// Apply the Android 12 manifest requirement to the exported test project only.
public sealed class AndroidManifestFix : IPostGenerateGradleAndroidProject
{
    public int callbackOrder => 100;
    public void OnPostGenerateGradleAndroidProject(string path)
    {
        const string ns = "http://schemas.android.com/apk/res/android";
        string file = Path.Combine(path, "src/main/AndroidManifest.xml");
        var xml = new XmlDocument();
        xml.Load(file);
        var app = xml.SelectSingleNode("/manifest/application");
        const string name = "com.unity3d.backgrounddownload.CompletionReceiver";
        foreach (XmlElement existing in app.SelectNodes("receiver"))
            if (existing.GetAttribute("name", ns) == name)
            {
                existing.SetAttribute("exported", ns, "false");
                xml.Save(file);
                return;
            }
        var receiver = xml.CreateElement("receiver");
        receiver.SetAttribute("name", ns, name);
        receiver.SetAttribute("exported", ns, "false");
        app.AppendChild(receiver);
        xml.Save(file);
    }
}
#endif
