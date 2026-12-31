// Temporary Windows x64 entry point during a multi-file upgrade.
// It must be independent of the .NET runtime being replaced.
#define WIN32_LEAN_AND_MEAN
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <wincrypt.h>
#include <bcrypt.h>

static WCHAR root[1024], stage[1024], path[1536], cmd[1600];
static BYTE io[128*1024], digest[32];
static HANDLE locked[1024];
static WIN32_FIND_DATAW found;
static STARTUPINFOW si;
static PROCESS_INFORMATION pi;
static DWORD used;
static BCRYPT_ALG_HANDLE alg;
static const WCHAR prefix[]=L".aether-apply-";

static BOOL normal(DWORD attrs) {
    return attrs!=INVALID_FILE_ATTRIBUTES && !(attrs & (FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT));
}
static DWORD attr(const WCHAR *name) {
    lstrcpyW(path,stage); lstrcatW(path,L"\\"); lstrcatW(path,name);
    return GetFileAttributesW(path);
}
static BOOL lockfile(const WCHAR *name) {
    if(!normal(attr(name)) || used>=1024) return FALSE;
    HANDLE h=CreateFileW(path,GENERIC_READ,FILE_SHARE_READ,NULL,OPEN_EXISTING,
                         FILE_FLAG_OPEN_REPARSE_POINT|FILE_FLAG_SEQUENTIAL_SCAN,NULL);
    if(h==INVALID_HANDLE_VALUE) return FALSE;
    locked[used++]=h;
    BY_HANDLE_FILE_INFORMATION info;
    return GetFileInformationByHandle(h,&info) && normal(info.dwFileAttributes);
}
static BOOL checkhash(BYTE *expected) {
    BCRYPT_HASH_HANDLE hash=NULL;
    if(BCryptCreateHash(alg,&hash,NULL,0,NULL,0,0)<0) return FALSE;
    BOOL ok=FALSE;
    DWORD n;
    while(ReadFile(locked[used-1],io,sizeof(io),&n,NULL)) {
        if(!n) {
            if(BCryptFinishHash(hash,digest,32,0)<0) break;
            ok=TRUE;
            for(int i=0;i<32;i++) if(digest[i]!=expected[i]) ok=FALSE;
            break;
        }
        if(BCryptHashData(hash,io,n,0)<0) break;
    }
    BCryptDestroyHash(hash);
    return ok;
}
// UTF-16 terminated strings, followed by raw SHA-256 digests.
static const WCHAR *take(BYTE **p, BYTE *end, int limit) {
    const WCHAR *start=(const WCHAR*)*p;
    for(int i=0;i<=limit && end-*p>=2;i++) {
        *p+=2;
        if(!start[i]) return start;
    }
    return NULL;
}
static BOOL validate(DATA_BLOB clear) {
    BYTE *p=clear.pbData, *end=p+clear.cbData;
    const WCHAR *data=take(&p,end,1023);
    if(!data || CompareStringOrdinal(data,-1,stage,-1,TRUE)!=CSTR_EQUAL) return FALSE;
    BOOL exe=FALSE,dll=FALSE;
    while(p<end) {
        const WCHAR *leaf=take(&p,end,160);
        if(!leaf || !*leaf || *leaf=='.' || end-p<32) return FALSE;
        for(const WCHAR *s=leaf;*s;s++) if(*s=='\\' || *s=='/' || *s==':') return FALSE;
        if(!lockfile(leaf) || !checkhash(p)) return FALSE;
        p+=32;
        if(!lstrcmpW(leaf,L"AETHER.exe")) exe=TRUE;
        if(!lstrcmpW(leaf,L"AETHER.dll")) dll=TRUE;
    }
    return exe && dll;
}
static BOOL recover(void) {
    if(!lockfile(L".rescue")) return FALSE;
    DATA_BLOB raw={0,io}, clear={0,NULL};
    if(!ReadFile(locked[0],io,sizeof(io),&raw.cbData,NULL) || raw.cbData==sizeof(io) ||
       !CryptUnprotectData(&raw,NULL,NULL,NULL,NULL,CRYPTPROTECT_UI_FORBIDDEN,&clear)) return FALSE;
    BOOL ok=validate(clear);
    LocalFree(clear.pbData);
    if(!ok) return FALSE;
    attr(L"AETHER.exe");
    lstrcpyW(cmd,L"\""); lstrcatW(cmd,path); lstrcatW(cmd,L"\" --aether-recover");
    si.cb=sizeof(si);
    if(!CreateProcessW(path,cmd,NULL,NULL,FALSE,0,NULL,stage,&si,&pi)) return FALSE;
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return TRUE;
}
static BOOL run(void) {
    DWORD n=GetModuleFileNameW(NULL,root,1024);
    if(!n || n>=940 || root[1]!=':') return FALSE;
    while(n && root[n-1]!='\\') --n;
    if(!n) return FALSE;
    root[n]=0;
    lstrcpyW(path,root); lstrcatW(path,prefix); lstrcatW(path,L"*");
    HANDLE search=FindFirstFileW(path,&found);
    if(search==INVALID_HANDLE_VALUE) return FALSE;
    BOOL match=FALSE;
    do {
        if(!(found.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY) || found.dwFileAttributes&FILE_ATTRIBUTE_REPARSE_POINT) continue;
        int offset=lstrlenW(prefix);
        if(lstrlenW(found.cFileName)!=offset+32) continue;
        BOOL guid=TRUE;
        for(int i=offset;i<offset+32;i++) {
            WCHAR c=found.cFileName[i];
            if(!(c>='0' && c<='9') && !(c>='a' && c<='f')) guid=FALSE;
        }
        if(!guid) continue;
        lstrcpyW(stage,root); lstrcatW(stage,found.cFileName);
        if(attr(L".complete")!=INVALID_FILE_ATTRIBUTES ||
           (!normal(attr(L".transaction-a")) && !normal(attr(L".transaction-b")))) continue;
        if(match) {FindClose(search);return FALSE;}
        match=TRUE;
        lstrcpyW(cmd,stage);
    } while(FindNextFileW(search,&found));
    DWORD error=GetLastError();
    FindClose(search);
    if(error!=ERROR_NO_MORE_FILES || !match || BCryptOpenAlgorithmProvider(&alg,BCRYPT_SHA256_ALGORITHM,NULL,0)<0) return FALSE;
    lstrcpyW(stage,cmd);
    BOOL ok=recover();
    while(used) CloseHandle(locked[--used]);
    BCryptCloseAlgorithmProvider(alg,0);
    return ok;
}
void WINAPI rescue_entry(void) {
    if(run()) ExitProcess(0);
    MessageBoxW(NULL,PRIMARYLANGID(GetUserDefaultUILanguage())==LANG_GERMAN ?
        L"Update unterbrochen. Bitte AETHER mit dem geprueften Originalpaket reparieren. Profil und Wiederherstellungsordner behalten." :
        L"Update interrupted. Repair AETHER with the verified original package. Keep your profile and recovery folders.",
        L"AETHER",MB_OK|MB_ICONERROR);
    ExitProcess(1);
}
