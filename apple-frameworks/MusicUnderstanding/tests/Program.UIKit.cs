// Copyright (c) 2026 Justin Wojciechowski.
// Licensed under the MIT License.

#if IOS || TVOS
using Foundation;
using UIKit;

namespace SwiftBindings.MusicUnderstanding.Tests;

public class Application
{
    static void Main(string[] args) => UIApplication.Main(args, null, typeof(TestAppDelegate));
}

[Register("TestAppDelegate")]
public class TestAppDelegate : UIApplicationDelegate
{
    public override UIWindow? Window { get; set; }

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        // The window lives on the UIKit scene (Info.plist scene manifest; Xcode 27 MT7199).
        global::SwiftBindings.Testing.SwiftBindingsSceneDelegate.Install(() => new TestMainViewController());
        return true;
    }
}

public class TestMainViewController : UIViewController
{
    static bool started;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.White;
        if (started)
            return;
        started = true;
        // The runner is async and must not be blocked on here: this is the UIKit main thread, and a
        // Swift async completion that hops back to the main queue would deadlock against a blocked
        // runner. Start it and let the run loop pump continuations.
        _ = RunTestsAsync();
    }

    private static async System.Threading.Tasks.Task RunTestsAsync()
    {
        try
        {
            await Tests.RunAsync();
        }
        catch (Exception ex)
        {
            // An exception escaping the runner is a harness failure, never a silent success.
            Tests.Log($"harness exception escaped the test runner: {ex}");
            Tests.Log("TEST FAILED: 1 failures", prefixed: false);
        }
    }
}
#endif
