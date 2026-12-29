#import <AppKit/AppKit.h>

// A disposable regular app for native hide/unhide checks on a Mac runner.
int main(void) {
    @autoreleasepool {
        NSApplication *app = NSApplication.sharedApplication;
        [app setActivationPolicy:NSApplicationActivationPolicyRegular];
        NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 320, 160)
                                                      styleMask:NSWindowStyleMaskTitled
                                                        backing:NSBackingStoreBuffered defer:NO];
        [window setTitle:@"AppLock window test"];
        [window center];
        [window makeKeyAndOrderFront:nil];
        NSString *root = NSBundle.mainBundle.bundlePath.stringByDeletingLastPathComponent;
        NSDate *deadline = [NSDate dateWithTimeIntervalSinceNow:90];
        __block unsigned long sample = 0;
        [NSTimer scheduledTimerWithTimeInterval:0.1 repeats:YES block:^(NSTimer *timer) {
            NSRunningApplication *current = NSRunningApplication.currentApplication;
            NSString *info = [NSString stringWithFormat:@"pid=%d sample=%lu active=%d hidden=%d visible=%d",
                current.processIdentifier, ++sample, app.active, app.hidden, window.visible];
            [info writeToFile:[root stringByAppendingPathComponent:@"diagnostic"] atomically:YES encoding:NSUTF8StringEncoding error:nil];
            if ([NSFileManager.defaultManager fileExistsAtPath:[root stringByAppendingPathComponent:@"finished"]] ||
                    deadline.timeIntervalSinceNow <= 0) [app terminate:nil];
        }];
        [app run];
    }
    return 0;
}
