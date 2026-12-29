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
        [app run];
    }
    return 0;
}
