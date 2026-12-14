#include "PluginBase/AppDelegateListener.h"
#include <string>

typedef void (^UnityHandleEventsForBackgroundURLSession)();

static NSString* _Nonnull kUnityBackgroungDownloadSessionID = @"UnityBackgroundDownload";
static NSURLSession* gUnityBackgroundDownloadSession = nil;

static NSURLSession* UnityBackgroundDownloadSession();
static NSURL* GetDestinationUri(NSString* dest, NSFileManager** fileManager)
{
    NSFileManager* manager = [NSFileManager defaultManager];
    NSURL* documents = [[manager URLsForDirectory: NSDocumentDirectory inDomains: NSUserDomainMask] lastObject];
    NSURL* destUri = [documents URLByAppendingPathComponent: dest];
    if (fileManager != NULL)
        *fileManager = manager;
    return destUri;
}

static NSString* MakeNSString(const char16_t* str)
{
    return [NSString stringWithCharacters: (const unichar*)str length: std::char_traits<char16_t>::length(str)];
}

static int32_t NSStringToUTF16(NSString* str, void* buffer, unsigned size)
{
    NSUInteger ret;
    BOOL converted = [str getBytes:buffer maxLength:size usedLength:&ret encoding:NSUTF16StringEncoding options:NSStringEncodingConversionAllowLossy range:NSMakeRange(0, str.length) remainingRange:nil];
    return converted ? (int32_t)ret : 0;
}

enum
{
    kStatusDownloading = 0,
    kStatusDone = 1,
    kStatusFailed = 2,
};

@interface UnityBackgroundDownload : NSObject
{
}

@property int status;
@property NSString* error;

@end

@implementation UnityBackgroundDownload
{
    int _status;
    NSString* _error;
}

@synthesize status = _status;
@synthesize error = _error;

- (id)init
{
    _status = kStatusDownloading;
    _error = nil;
    return self;
}

@end


@interface UnityBackgroundDownloadDelegate : NSObject<NSURLSessionDownloadDelegate>
{
}

@property (nullable) UnityHandleEventsForBackgroundURLSession finishEventsHandler;

+ (void)setFinishEventsHandler:(nonnull UnityHandleEventsForBackgroundURLSession)handler;

@end


@implementation UnityBackgroundDownloadDelegate
{
    NSMutableDictionary<NSURLSessionDownloadTask*, UnityBackgroundDownload*>* backgroundDownloads;
    UnityHandleEventsForBackgroundURLSession _finishEventsHandler;
    BOOL _restorationComplete;
}

@synthesize finishEventsHandler = _finishEventsHandler;

+ (void)setFinishEventsHandler:(nonnull UnityHandleEventsForBackgroundURLSession)handler
{
    NSURLSession* session = UnityBackgroundDownloadSession();
    UnityBackgroundDownloadDelegate* delegate = (UnityBackgroundDownloadDelegate*)session.delegate;
    delegate.finishEventsHandler = handler;
}

- (id)init
{
    self = [super init];
    if (self)
    {
        backgroundDownloads = [[NSMutableDictionary<NSURLSessionDownloadTask*, UnityBackgroundDownload*> alloc] init];
        _restorationComplete = NO;
    }
    return self;
}

- (void)URLSession:(NSURLSession *)session downloadTask:(NSURLSessionDownloadTask *)downloadTask didFinishDownloadingToURL:(NSURL *)location
{
    NSFileManager* fileManager;
    NSURL* destUri = GetDestinationUri(downloadTask.taskDescription, &fileManager);
    NSError* moveError = nil;
    BOOL directoryReady = [fileManager createDirectoryAtURL:[destUri URLByDeletingLastPathComponent]
                                  withIntermediateDirectories:YES attributes:nil error:&moveError];
    BOOL committed = NO;
    if (directoryReady)
    {
        if ([fileManager fileExistsAtPath:destUri.path])
        {
            committed = [fileManager replaceItemAtURL:destUri withItemAtURL:location
                backupItemName:nil options:0 resultingItemURL:nil error:&moveError] != nil;
        }
        else
        {
            committed = [fileManager moveItemAtURL:location toURL:destUri error:&moveError];
        }
    }
    @synchronized(self)
    {
        UnityBackgroundDownload* download = [backgroundDownloads objectForKey:downloadTask];
        if (download != nil)
        {
            download.status = committed ? kStatusDone : kStatusFailed;
            if (!committed)
                download.error = moveError.localizedDescription ?: @"Failed to commit downloaded file";
        }
    }
}

- (void)URLSession:(NSURLSession *)session task:(NSURLSessionTask *)task didCompleteWithError:(NSError *)error
{
    if (error != nil)
    {
        @synchronized(self)
        {
            UnityBackgroundDownload* download = [backgroundDownloads objectForKey:(NSURLSessionDownloadTask*)task];
            if (download != nil)
            {
                download.status = kStatusFailed;
                download.error = error.localizedDescription;
            }
        }
    }
}

- (void)URLSessionDidFinishEventsForBackgroundURLSession:(NSURLSession *)session
{
    if (self.finishEventsHandler != nil)
    {
        dispatch_async(dispatch_get_main_queue(), self.finishEventsHandler);
        self.finishEventsHandler = nil;
    }
}

- (NSURLSessionDownloadTask*)newSessionTask:(NSURLSession*)session withRequest:(NSURLRequest*)request forDestination:(NSString*)dest
{
    NSURLSessionDownloadTask *task = [session downloadTaskWithRequest: request];
    task.taskDescription = dest;
    UnityBackgroundDownload* download = [[UnityBackgroundDownload alloc] init];
    @synchronized(self)
    {
        [backgroundDownloads setObject:download forKey:task];
    }
    return task;
}

- (void)collectTasksForSession:(NSURLSession*)session
{
    [session getTasksWithCompletionHandler:^(NSArray<NSURLSessionDataTask *> * _Nonnull dataTasks, NSArray<NSURLSessionUploadTask *> * _Nonnull uploadTasks, NSArray<NSURLSessionDownloadTask *> * _Nonnull downloadTasks) {
        @synchronized(self)
        {
            for (NSURLSessionDownloadTask* task in downloadTasks)
            {
                if ([backgroundDownloads objectForKey:task] == nil)
                    [backgroundDownloads setObject:[[UnityBackgroundDownload alloc] init] forKey:task];
            }
            _restorationComplete = YES;
        }
    }];
}
- (NSInteger)taskCount
{
    @synchronized(self)
    {
        return _restorationComplete ? (NSInteger)backgroundDownloads.count : -1;
    }
}

- (void)getAllTasks:(void**)downloads
{
    @synchronized(self)
    {
        NSUInteger i = 0;
        for (NSURLSessionDownloadTask* task in backgroundDownloads)
            downloads[i++] = (__bridge void*)task;
    }
}

- (int)taskStatus:(NSURLSessionDownloadTask*)task
{
    @synchronized(self)
    {
        UnityBackgroundDownload* download = [backgroundDownloads objectForKey:task];
        return download == nil ? kStatusFailed : download.status;
    }
}

- (NSString*)taskError:(NSURLSessionDownloadTask*)task
{
    @synchronized(self)
    {
        UnityBackgroundDownload* download = [backgroundDownloads objectForKey:task];
        if (download != nil && download.error != nil)
            return download.error;
    }
    return @"Unknown or expired background task";
}

- (void)removeTask:(NSURLSessionDownloadTask*)task
{
    [task cancel];
    @synchronized(self)
    {
        [backgroundDownloads removeObjectForKey:task];
    }
}

@end


static NSURLSession* UnityBackgroundDownloadSession()
{
    if (gUnityBackgroundDownloadSession == nil)
    {
        NSURLSessionConfiguration* config = [NSURLSessionConfiguration backgroundSessionConfigurationWithIdentifier: kUnityBackgroungDownloadSessionID];
        UnityBackgroundDownloadDelegate* delegate = [[UnityBackgroundDownloadDelegate alloc] init];
        gUnityBackgroundDownloadSession = [NSURLSession sessionWithConfiguration: config delegate: delegate delegateQueue: nil];
        [delegate collectTasksForSession: gUnityBackgroundDownloadSession];
    }

    return gUnityBackgroundDownloadSession;
}

@interface BackgroundDownloadAppListener : NSObject<AppDelegateListener>

@end

@implementation BackgroundDownloadAppListener

- (void)applicationWillFinishLaunchingWithOptions:(NSNotification*)notification
{
    UnityBackgroundDownloadSession();
}

- (void)onHandleEventsForBackgroundURLSession:(NSNotification *)notification
{
    NSDictionary* args = notification.userInfo;
    if (args != nil)
    {
        UnityHandleEventsForBackgroundURLSession handler = [args objectForKey:kUnityBackgroungDownloadSessionID];
        [UnityBackgroundDownloadDelegate setFinishEventsHandler: handler];
    }
}

@end

static BackgroundDownloadAppListener* s_AppEventListener;

class UnityBackgroundDownloadRegistrator
{
public:
    UnityBackgroundDownloadRegistrator()
    {
        s_AppEventListener = [[BackgroundDownloadAppListener alloc] init];
        UnityRegisterAppDelegateListener(s_AppEventListener);
    }
};

static UnityBackgroundDownloadRegistrator gRegistrator;


extern "C" void* UnityBackgroundDownloadCreateRequest(const char16_t* url)
{
    NSURL* downloadUrl = [NSURL URLWithString: MakeNSString(url)];
    NSMutableURLRequest* request = [[NSMutableURLRequest alloc] init];
    request.HTTPMethod = @"GET";
    request.URL = downloadUrl;
    return (__bridge_retained void*)request;
}

extern "C" void UnityBackgroundDownloadAddRequestHeader(void* req, const char16_t* header, const char16_t* value)
{
    NSMutableURLRequest* request = (__bridge NSMutableURLRequest*)req;
    [request setValue: MakeNSString(value) forHTTPHeaderField: MakeNSString(header)];
}

extern "C" void* UnityBackgroundDownloadStart(void* req, const char16_t* dest)
{
    NSMutableURLRequest* request = (__bridge_transfer NSMutableURLRequest*)req;
    NSString* destPath = MakeNSString(dest);
    NSURLSession* session = UnityBackgroundDownloadSession();
    UnityBackgroundDownloadDelegate* delegate = (UnityBackgroundDownloadDelegate*)session.delegate;
    NSURLSessionDownloadTask *task = [delegate newSessionTask: session withRequest: request forDestination: destPath];
    [task resume];
    return (__bridge void*)task;
}

extern "C" int32_t UnityBackgroundDownloadGetCount()
{
    NSURLSession* session = UnityBackgroundDownloadSession();
    UnityBackgroundDownloadDelegate* delegate = (UnityBackgroundDownloadDelegate*)session.delegate;
    return (int32_t)[delegate taskCount];
}

extern "C" void UnityBackgroundDownloadGetAll(void** downloads)
{
    NSURLSession* session = UnityBackgroundDownloadSession();
    UnityBackgroundDownloadDelegate* delegate = (UnityBackgroundDownloadDelegate*)session.delegate;
    [delegate getAllTasks:downloads];
}

extern "C" int32_t UnityBackgroundDownloadGetUrl(void* download, char* buffer)
{
    NSURLSessionDownloadTask* task = (__bridge NSURLSessionDownloadTask*)download;
    NSString* url = task.originalRequest.URL.absoluteString;
    return NSStringToUTF16(url, buffer, 2048);
}

extern "C" int32_t UnityBackgroundDownloadGetFilePath(void* download, char* buffer)
{
    NSURLSessionDownloadTask* task = (__bridge NSURLSessionDownloadTask*)download;
    NSString* dest = task.taskDescription;
    return NSStringToUTF16(dest, buffer, 2048);
}

extern "C" int32_t UnityBackgroundDownloadGetStatus(void* download)
{
    NSURLSession* session = UnityBackgroundDownloadSession();
    UnityBackgroundDownloadDelegate* delegate = (UnityBackgroundDownloadDelegate*)session.delegate;
    NSURLSessionDownloadTask* task = (__bridge NSURLSessionDownloadTask*)download;
    return (int)[delegate taskStatus:task];
}

extern "C" float UnityBackgroundDownloadGetProgress(void* download)
{
    int status = UnityBackgroundDownloadGetStatus(download);
    if (status == kStatusDone)
        return 1.0f;
    if (status == kStatusFailed)
        return -1.0f;
    if (UnityiOS111orNewer())
    {
        NSURLSessionDownloadTask* task = (__bridge NSURLSessionDownloadTask*)download;
        return (float)task.progress.fractionCompleted;
    }
    return -1.0f;
}

extern "C" int32_t UnityBackgroundDownloadGetError(void* download, void* buffer)
{
    NSURLSession* session = UnityBackgroundDownloadSession();
    UnityBackgroundDownloadDelegate* delegate = (UnityBackgroundDownloadDelegate*)session.delegate;
    NSURLSessionDownloadTask* task = (__bridge NSURLSessionDownloadTask*)download;
    NSString* error = [delegate taskError:task];
    return NSStringToUTF16(error, buffer, 2048);
}

extern "C" void UnityBackgroundDownloadDestroy(void* download)
{
    NSURLSessionDownloadTask* task = (__bridge NSURLSessionDownloadTask*)download;
    NSURLSession* session = UnityBackgroundDownloadSession();
    UnityBackgroundDownloadDelegate* delegate = (UnityBackgroundDownloadDelegate*)session.delegate;
    [delegate removeTask: task];
}
