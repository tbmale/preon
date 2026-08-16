interface ICsharpResult {
    error: boolean;
    value: any;
}

// ---------------------------------------------------------------------------
// Async signatures (promise-returning)
// ---------------------------------------------------------------------------

type CsharpStaticAsync = (assemblyName: string | null, className: string, methodName: string, args: any[], asObject?: boolean) => Promise<ICsharpResult>;
type CsharpNewAsync = (assemblyName: string | null, className: string, args: any[]) => Promise<ICsharpResult>;
type CsharpCallAsync = (objectName: string, methodName: string, args: any[], asObject?: boolean) => Promise<ICsharpResult>;
type CsharpGetAsync = (assemblyName: string | null, classOrObjectName: string, property: string, asObject?: boolean) => Promise<ICsharpResult>;
type CsharpSetAsync = (assemblyName: string | null, classOrObjectName: string, property: string, value: any) => Promise<ICsharpResult>;
type CsharpLoadDllAsync = (dllPath: string) => Promise<ICsharpResult>;
type CsharpRemoveAsync = (objectRef: string) => Promise<ICsharpResult>;
type CsharpReadResourceAsync = (resourceName: string, dllName?: string | null) => Promise<ICsharpResult>;
type CsharpExtractResourceAsync = (resourceName: string, path: string, extractFrom?: string | null) => Promise<ICsharpResult>;
type GetMainWindowIDAsync = () => Promise<string>;

// ---------------------------------------------------------------------------
// Sync signatures (blocking, return ICsharpResult directly)
// ---------------------------------------------------------------------------

type CsharpStatic = (assemblyName: string | null, className: string, methodName: string, args: any[], asObject?: boolean) => ICsharpResult;
type CsharpNew = (assemblyName: string | null, className: string, args: any[]) => ICsharpResult;
type CsharpCall = (objectName: string, methodName: string, args: any[], asObject?: boolean) => ICsharpResult;
type CsharpGet = (assemblyName: string | null, classOrObjectName: string, property: string, asObject?: boolean) => ICsharpResult;
type CsharpSet = (assemblyName: string | null, classOrObjectName: string, property: string, value: any) => ICsharpResult;
type CsharpLoadDll = (dllPath: string) => ICsharpResult;
type CsharpRemove = (objectRef: string) => ICsharpResult;
type CsharpReadResource = (resourceName: string, dllName?: string | null) => ICsharpResult;
type CsharpExtractResource = (resourceName: string, path: string, extractFrom?: string | null) => ICsharpResult;
type GetMainWindowID = () => string;

declare global {
    namespace preon {
        // async
        function csharpstaticasync(assemblyName: string | null, className: string, methodName: string, args: any[], asObject?: boolean): Promise<ICsharpResult>;
        function csharpnewasync(assemblyName: string | null, className: string, args: any[]): Promise<ICsharpResult>;
        function csharpasync(objectName: string, methodName: string, args: any[], asObject?: boolean): Promise<ICsharpResult>;
        function csharpgetasync(assemblyName: string | null, classOrObjectName: string, property: string, asObject?: boolean): Promise<ICsharpResult>;
        function csharpsetasync(assemblyName: string | null, classOrObjectName: string, property: string, value: any): Promise<ICsharpResult>;
        function csharpdllasync(dllPath: string): Promise<ICsharpResult>;
        function csharpremoveasync(objectRef: string): Promise<ICsharpResult>;
        function csharpresourcereadasync(resourceName: string, dllName?: string | null): Promise<ICsharpResult>;
        function csharpresourceextractasync(resourceName: string, path: string, extractFrom?: string | null): Promise<ICsharpResult>;
        function getmainwindowidasync(): Promise<string>;

        // sync (blocking)
        function csharpstatic(assemblyName: string | null, className: string, methodName: string, args: any[], asObject?: boolean): ICsharpResult;
        function csharpnew(assemblyName: string | null, className: string, args: any[]): ICsharpResult;
        function csharp(objectName: string, methodName: string, args: any[], asObject?: boolean): ICsharpResult;
        function csharpget(assemblyName: string | null, classOrObjectName: string, property: string, asObject?: boolean): ICsharpResult;
        function csharpset(assemblyName: string | null, classOrObjectName: string, property: string, value: any): ICsharpResult;
        function csharpdll(dllPath: string): ICsharpResult;
        function csharpremove(objectRef: string): ICsharpResult;
        function csharpresourceread(resourceName: string, dllName?: string | null): ICsharpResult;
        function csharpresourceextract(resourceName: string, path: string, extractFrom?: string | null): ICsharpResult;
        function getmainwindowid(): string;

        // window / process
        function getArguments(): Promise<string[]>;
        function close(): Promise<ICsharpResult>;
        function abortclose(): Promise<ICsharpResult>;
        function setformtitle(title: string): void;

        function setFormWidth(width: number): Promise<ICsharpResult>;
        function getFormWidth(): Promise<number>;
        function setFormHeight(height: number): Promise<ICsharpResult>;
        function getFormHeight(): Promise<number>;
        function setFormSize(width: number, height: number): Promise<ICsharpResult>;
        function setMinimumSize(width: number, height: number): Promise<ICsharpResult>;
        function setPosition(x: number, y: number): Promise<ICsharpResult>;
        function center(): Promise<ICsharpResult>;
        function setResizable(status: boolean): Promise<ICsharpResult>;
        function minimize(): Promise<ICsharpResult>;
        function maximize(): Promise<ICsharpResult>;
        function setHidden(status: boolean): Promise<ICsharpResult>;
        function setIcon(svg: string, mimeType?: string): Promise<ICsharpResult>;
        function setIconFile(path: string): Promise<ICsharpResult>;

        function base64ToArrayBuffer(base64: string): ArrayBufferLike;
        function arrayBufferToBase64(arrayBuffer: ArrayBufferLike | Uint8Array): string;
        function unpack(messagePack: ArrayBufferLike | Uint8Array): any;
        function pack(value: any): Uint8Array;

        const Async: {
            StaticCall: CsharpStaticAsync;
            Call: CsharpCallAsync;
            New: CsharpNewAsync;
            LoadDll: CsharpLoadDllAsync;
            Set: CsharpSetAsync;
            Get: CsharpGetAsync;
            Remove: CsharpRemoveAsync;
            ReadResource: CsharpReadResourceAsync;
            ExtractResource: CsharpExtractResourceAsync;
            GetMainWindowID: GetMainWindowIDAsync;
        };

        const Sync: {
            StaticCall: CsharpStatic;
            Call: CsharpCall;
            New: CsharpNew;
            LoadDll: CsharpLoadDll;
            Set: CsharpSet;
            Get: CsharpGet;
            Remove: CsharpRemove;
            ReadResource: CsharpReadResource;
            ExtractResource: CsharpExtractResource;
            GetMainWindowID: GetMainWindowID;
        };
    }
}

export { };
