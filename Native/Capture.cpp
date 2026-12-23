#include <windows.h>
#include <d3d11.h>
#include <audioclient.h>
#include <mmdeviceapi.h>
#include <audioclientactivationparams.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <algorithm>
#include <memory>

using namespace winrt;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

#define API extern "C" __declspec(dllexport)
struct Video {
    HWND window{};
    DWORD pid{};
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> staging;
    GraphicsCaptureItem item{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    GraphicsCaptureSession session{nullptr};
    IDirect3DDevice runtime{nullptr};
    SizeInt32 size{};
    DXGI_FORMAT format=DXGI_FORMAT_B8G8R8A8_UNORM;
    DirectXPixelFormat pixels=DirectXPixelFormat::B8G8R8A8UIntNormalized;
    HDC dc{};
    HBITMAP image{};
    HGDIOBJ previous{};
    void* bits{};
    int width{},height{};
    ~Video() noexcept {
        try{if(session)session.Close();if(pool)pool.Close();}catch(...){}
        if(previous)SelectObject(dc,previous);
        if(image)DeleteObject(image);
        if(dc)DeleteDC(dc);
    }
    void verify(){
        DWORD actual=0;
        if(!window || !pid || !GetWindowThreadProcessId(window,&actual) || actual!=pid)
            throw hresult_error(E_HANDLE);
    }
    void open(bool cursor,bool limit){
        verify();
        auto factory=get_activation_factory<GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
        check_hresult(factory->CreateForWindow(window,guid_of<GraphicsCaptureItem>(),put_abi(item)));
        check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr,0,D3D11_SDK_VERSION,device.put(),nullptr,context.put()));
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(),reinterpret_cast<IInspectable**>(put_abi(runtime))));
        size=item.Size();
        if(size.Width<2||size.Height<2)throw hresult_error(E_INVALIDARG);
        double scale=limit?(std::min)({1.,1920./size.Width,1080./size.Height}):1.;
        width=int(size.Width*scale)&~1;height=int(size.Height*scale)&~1;
        if(width<2||height<2||width>8192||height>8192)throw hresult_error(E_INVALIDARG);
        pool=Direct3D11CaptureFramePool::CreateFreeThreaded(runtime,pixels,2,size);
        session=pool.CreateCaptureSession(item);
        if(auto v=session.try_as<IGraphicsCaptureSession2>())v.IsCursorCaptureEnabled(cursor);
        session.StartCapture();
    }
    // Pixel buffers never come from the desktop DC, only from the selected capture item.
    int read(unsigned char* output){
        verify();
        if(IsIconic(window))return 2;
        auto frame=pool.TryGetNextFrame();
        if(!frame)return 0;
        auto updated=frame.ContentSize();
        if(updated.Width<2||updated.Height<2)return 2;
        if(size.Width!=updated.Width||size.Height!=updated.Height){
            frame.Close();size=updated;staging=nullptr;
            pool.Recreate(runtime,pixels,2,size);
            return 0;
        }
        auto access=frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D),texture.put_void()));
        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);
        if(desc.Width<(UINT)size.Width||desc.Height<(UINT)size.Height||desc.Format!=format)return 0;
        if(!staging){
            desc.Usage=D3D11_USAGE_STAGING;desc.BindFlags=desc.MiscFlags=0;
            desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
            check_hresult(device->CreateTexture2D(&desc,nullptr,staging.put()));
        }
        context->CopyResource(staging.get(),texture.get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check_hresult(context->Map(staging.get(),0,D3D11_MAP_READ,0,&mapped));
        struct Unmap{Video& v;~Unmap(){v.context->Unmap(v.staging.get(),0);}} unmap{*this};
        if(size.Width-width>=0 && size.Width-width<=1 && size.Height-height>=0 && size.Height-height<=1){
            for(int y=0;y<height;y++)memcpy(output+y*width*4,(BYTE*)mapped.pData+y*mapped.RowPitch,width*4);
        }else{
            BITMAPINFO b{};auto& h=b.bmiHeader;
            h.biSize=sizeof h;h.biPlanes=1;h.biBitCount=32;h.biWidth=width;h.biHeight=-height;
            if(!dc){
                dc=CreateCompatibleDC(nullptr);
                image=CreateDIBSection(dc,&b,DIB_RGB_COLORS,&bits,nullptr,0);
                if(!dc||!image||!bits)throw hresult_error(E_OUTOFMEMORY);
                previous=SelectObject(dc,image);
                SetStretchBltMode(dc,HALFTONE);SetBrushOrgEx(dc,0,0,nullptr);
            }
            double scale=(std::min)(double(width)/size.Width,double(height)/size.Height);
            int w=int(size.Width*scale),ht=int(size.Height*scale);
            PatBlt(dc,0,0,width,height,BLACKNESS);
            h.biWidth=mapped.RowPitch/4;h.biHeight=-size.Height;
            if(!StretchDIBits(dc,(width-w)/2,(height-ht)/2,w,ht,0,0,size.Width,size.Height,mapped.pData,&b,DIB_RGB_COLORS,SRCCOPY))
                throw hresult_error(E_FAIL);
            GdiFlush();memcpy(output,bits,width*height*4);
        }
        return 1;
    }
};
API HRESULT OpenVideo(HWND window,DWORD pid,int cursor,int limit,Video** result,int* width,int* height) noexcept{
    try{
        auto v=std::make_unique<Video>();v->window=window;v->pid=pid;v->open(cursor,limit);
        *width=v->width;*height=v->height;*result=v.release();return S_OK;
    }catch(...){return to_hresult();}
}
API int ReadVideo(Video* v,unsigned char* pixels) noexcept{try{return v->read(pixels);}catch(...){return to_hresult();}}
API void CloseVideo(Video* v) noexcept{delete v;}

struct Activation : implements<Activation,IActivateAudioInterfaceCompletionHandler,non_agile,::IAgileObject> {
    handle ready{CreateEvent(nullptr,TRUE,FALSE,nullptr)};
    com_ptr<IAudioClient> client;
    HRESULT status=E_FAIL;
    HRESULT __stdcall ActivateCompleted(IActivateAudioInterfaceAsyncOperation* op) noexcept override{
        com_ptr<IUnknown> obj;
        HRESULT hr=op->GetActivateResult(&status,obj.put());
        if(FAILED(hr))status=hr;
        if(SUCCEEDED(status)&&obj)status=obj->QueryInterface(__uuidof(IAudioClient),client.put_void());
        SetEvent(ready.get());return S_OK;
    }
};
struct Audio{
    com_ptr<IAudioClient> client;
    com_ptr<IAudioCaptureClient> stream;
    ~Audio(){if(client)client->Stop();}
};
API HRESULT OpenAudio(DWORD pid, Audio** result) noexcept{
    try{
        auto completion=make_self<Activation>();
        AUDIOCLIENT_ACTIVATION_PARAMS params{};
        params.ActivationType=AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
        params.ProcessLoopbackParams={pid,PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE};
        PROPVARIANT value{};value.vt=VT_BLOB;value.blob={sizeof(params),(BYTE*)&params};
        com_ptr<IActivateAudioInterfaceAsyncOperation> op;
        check_hresult(ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,__uuidof(IAudioClient),
            &value,completion.get(),op.put()));
        if(WaitForSingleObject(completion->ready.get(),3000)!=WAIT_OBJECT_0)return E_ABORT;
        check_hresult(completion->status);
        auto audio=std::make_unique<Audio>();
        audio->client=completion->client;
        if(!audio->client)return E_NOINTERFACE;
        WAVEFORMATEX format{WAVE_FORMAT_PCM,2,48000,192000,4,16,0};
        check_hresult(audio->client->Initialize(AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_LOOPBACK|AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM|AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
            2000000,0,&format,nullptr));
        check_hresult(audio->client->GetService(__uuidof(IAudioCaptureClient),audio->stream.put_void()));
        check_hresult(audio->client->Start());*result=audio.release();return S_OK;
    }catch(...){return to_hresult();}
}
API int ReadAudio(Audio* a,BYTE* target,int capacity) noexcept{
    int used=0;UINT32 frames=0;
    for(;;){
        auto hr=a->stream->GetNextPacketSize(&frames);
        if(FAILED(hr))return hr;
        if(!frames||frames*4>capacity-used)return used;
        BYTE* data=nullptr;DWORD flags=0;
        hr=a->stream->GetBuffer(&data,&frames,&flags,nullptr,nullptr);
        if(FAILED(hr))return hr;
        if(flags&AUDCLNT_BUFFERFLAGS_SILENT)memset(target+used,0,frames*4);
        else memcpy(target+used,data,frames*4);
        used+=frames*4;a->stream->ReleaseBuffer(frames);
    }
}
API void CloseAudio(Audio* a) noexcept{delete a;}
