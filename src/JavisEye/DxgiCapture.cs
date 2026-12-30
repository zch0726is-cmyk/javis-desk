// DxgiCapture.cs - DXGI Desktop Duplication capture backend for JAVIS Eye (pure COM interop, C# 5)
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace JavisEye
{
    internal enum DxgiResult { Timeout, Frame, Lost, Failed }

    internal sealed class DxgiCapture : IDisposable
    {
        public const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
        public const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
        public const int DXGI_ERROR_ACCESS_DENIED = unchecked((int)0x887A002B);
        public const int DXGI_ERROR_INVALID_CALL = unchecked((int)0x887A0001);
        public const int DXGI_ERROR_SESSION_DISCONNECTED = unchecked((int)0x887A0028);

        private const int D3D_DRIVER_TYPE_HARDWARE = 1;
        private const int D3D_DRIVER_TYPE_WARP = 5;
        private const uint D3D11_SDK_VERSION = 7;
        private const int D3D11_USAGE_STAGING = 3;
        private const uint D3D11_CPU_ACCESS_READ = 0x20000;
        private const uint D3D11_MAP_READ = 1;
        private const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;

        public string LastError = "";
        public int Width, Height;
        public uint LastAccumulatedFrames;
        public uint LastMetadataBytes;

        private IntPtr device, context, duplication, staging;
        private int stagingW, stagingH;
        public bool Ready { get { return duplication != IntPtr.Zero; } }

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
            int[] featureLevels, uint featureLevelCount, uint sdkVersion,
            out IntPtr ppDevice, out int featureLevel, out IntPtr ppContext);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct DXGI_OUTDUPL_POINTER_POSITION { public POINT Position; public int Visible; }

        [StructLayout(LayoutKind.Sequential)]
        public struct DXGI_OUTDUPL_FRAME_INFO
        {
            public long LastPresentTime;
            public long LastMouseUpdateTime;
            public uint AccumulatedFrames;
            public int RectsCoalesced;
            public int ProtectedContentMaskedOut;
            public DXGI_OUTDUPL_POINTER_POSITION PointerPosition;
            public uint TotalMetadataBufferSize;
            public uint PointerShapeBufferSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_MODE_DESC
        {
            public uint Width, Height, RefreshNum, RefreshDen, Format, ScanlineOrdering, Scaling;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_OUTDUPL_DESC
        {
            public DXGI_MODE_DESC ModeDesc;
            public int Rotation;
            public int DesktopImageInSystemMemory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_SAMPLE_DESC { public uint Count, Quality; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_TEXTURE2D_DESC
        {
            public uint Width, Height, MipLevels, ArraySize;
            public int Format;
            public DXGI_SAMPLE_DESC SampleDesc;
            public int Usage;
            public uint BindFlags, CPUAccessFlags, MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_MAPPED_SUBRESOURCE
        {
            public IntPtr pData;
            public uint RowPitch, DepthPitch;
        }

        [ComImport, Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIDevice
        {
            // IDXGIObject
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData();
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
            // IDXGIDevice
            [PreserveSig] int GetAdapter(out IntPtr pAdapter);
        }

        [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            [PreserveSig] int EnumOutputs(uint index, out IntPtr output);
        }

        [ComImport, Guid("00cddea8-939b-4b83-a340-a685226666cc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIOutput1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            // IDXGIOutput
            void GetDesc(); void GetDisplayModeList(); void FindClosestMatchingMode(); void WaitForVBlank();
            void TakeOwnership(); void ReleaseOwnership(); void GetGammaControlCapabilities(); void SetGammaControl();
            void GetGammaControl(); void SetDisplaySurface(); void GetDisplaySurfaceData(); void GetFrameStatistics();
            // IDXGIOutput1
            void GetDisplayModeList1(); void FindClosestMatchingMode1(); void GetDisplaySurfaceData1();
            [PreserveSig] int DuplicateOutput(IntPtr device, out IntPtr duplication);
        }

        [ComImport, Guid("191cfac3-a341-470d-b26e-a864f428319c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIOutputDuplication
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            [PreserveSig] void GetDesc(out DXGI_OUTDUPL_DESC desc);
            [PreserveSig] int AcquireNextFrame(uint timeoutMs, out DXGI_OUTDUPL_FRAME_INFO info, out IntPtr resource);
            void GetFrameDirtyRects(); void GetFrameMoveRects(); void GetFramePointerShape();
            void MapDesktopSurface(); void UnMapDesktopSurface();
            [PreserveSig] int ReleaseFrame();
        }

        [ComImport, Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ID3D11Device
        {
            [PreserveSig] int CreateBuffer();
            [PreserveSig] int CreateTexture1D();
            [PreserveSig] int CreateTexture2D(ref D3D11_TEXTURE2D_DESC desc, IntPtr initialData, out IntPtr texture);
        }

        [ComImport, Guid("c0bfa96c-e089-44fb-8eaf-26f8796190da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ID3D11DeviceContext
        {
            // ID3D11DeviceChild
            void GetDevice(); void GetPrivateData(); void SetPrivateData(); void SetPrivateDataInterface();
            // ID3D11DeviceContext
            void VSSetConstantBuffers(); void PSSetShaderResources(); void PSSetShader(); void PSSetSamplers();
            void VSSetShader(); void DrawIndexed(); void Draw();
            [PreserveSig] int Map(IntPtr resource, uint subresource, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE mapped);
            [PreserveSig] void Unmap(IntPtr resource, uint subresource);
            void PSSetConstantBuffers(); void IASetInputLayout(); void IASetVertexBuffers(); void IASetIndexBuffer();
            void DrawIndexedInstanced(); void DrawInstanced(); void GSSetConstantBuffers(); void GSSetShader();
            void IASetPrimitiveTopology(); void VSSetShaderResources(); void VSSetSamplers(); void Begin(); void End();
            void GetData(); void SetPredication(); void GSSetShaderResources(); void GSSetSamplers();
            void OMSetRenderTargets(); void OMSetRenderTargetsAndUnorderedAccessViews(); void OMSetBlendState();
            void OMSetDepthStencilState(); void SOSetTargets(); void DrawAuto(); void DrawIndexedInstancedIndirect();
            void DrawInstancedIndirect(); void Dispatch(); void DispatchIndirect(); void RSSetState();
            void RSSetViewports(); void RSSetScissorRects(); void CopySubresourceRegion();
            [PreserveSig] void CopyResource(IntPtr dst, IntPtr src);
        }

        [ComImport, Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ID3D11Texture2D
        {
            void GetDevice(); void GetPrivateData(); void SetPrivateData(); void SetPrivateDataInterface();
            void GetType(); void SetEvictionPriority(); void GetEvictionPriority();
            [PreserveSig] void GetDesc(out D3D11_TEXTURE2D_DESC desc);
        }

        private static void Rel(ref IntPtr p)
        {
            if (p != IntPtr.Zero) { try { Marshal.Release(p); } catch { } p = IntPtr.Zero; }
        }

        private static void RelObj(object o)
        {
            if (o != null) { try { Marshal.ReleaseComObject(o); } catch { } }
        }

        public bool Init()
        {
            Dispose();
            IntPtr dev = IntPtr.Zero, ctx = IntPtr.Zero;
            try
            {
                int fl;
                int hr = D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero, 0, null, 0, D3D11_SDK_VERSION, out dev, out fl, out ctx);
                if (hr < 0)
                    hr = D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_TYPE_WARP, IntPtr.Zero, 0, null, 0, D3D11_SDK_VERSION, out dev, out fl, out ctx);
                if (hr < 0) { LastError = "D3D11CreateDevice 0x" + hr.ToString("X8"); return false; }

                IDXGIDevice dxgiDev = (IDXGIDevice)Marshal.GetObjectForIUnknown(dev);
                IntPtr adapterPtr;
                hr = dxgiDev.GetAdapter(out adapterPtr);
                RelObj(dxgiDev);
                if (hr < 0 || adapterPtr == IntPtr.Zero) { LastError = "GetAdapter 0x" + hr.ToString("X8"); return false; }

                IDXGIAdapter adapter = (IDXGIAdapter)Marshal.GetObjectForIUnknown(adapterPtr);
                IntPtr outputPtr;
                hr = adapter.EnumOutputs(0, out outputPtr);
                RelObj(adapter);
                Rel(ref adapterPtr);
                if (hr < 0 || outputPtr == IntPtr.Zero) { LastError = "EnumOutputs 0x" + hr.ToString("X8"); return false; }

                Guid iidOut1 = typeof(IDXGIOutput1).GUID;
                IntPtr out1Ptr;
                hr = Marshal.QueryInterface(outputPtr, ref iidOut1, out out1Ptr);
                Rel(ref outputPtr);
                if (hr < 0 || out1Ptr == IntPtr.Zero) { LastError = "IDXGIOutput1 QI 0x" + hr.ToString("X8"); return false; }

                IDXGIOutput1 out1 = (IDXGIOutput1)Marshal.GetObjectForIUnknown(out1Ptr);
                IntPtr dupPtr;
                hr = out1.DuplicateOutput(dev, out dupPtr);
                RelObj(out1);
                Rel(ref out1Ptr);
                if (hr < 0 || dupPtr == IntPtr.Zero) { LastError = "DuplicateOutput 0x" + hr.ToString("X8"); return false; }

                duplication = dupPtr;
                device = dev; dev = IntPtr.Zero;
                context = ctx; ctx = IntPtr.Zero;

                IDXGIOutputDuplication dup = (IDXGIOutputDuplication)Marshal.GetObjectForIUnknown(duplication);
                DXGI_OUTDUPL_DESC dd;
                dup.GetDesc(out dd);
                RelObj(dup);
                Width = (int)dd.ModeDesc.Width;
                Height = (int)dd.ModeDesc.Height;
                LastError = "";
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                Dispose();
                return false;
            }
            finally
            {
                Rel(ref dev);
                Rel(ref ctx);
            }
        }

        private bool EnsureStaging(int w, int h, int format)
        {
            if (staging != IntPtr.Zero && stagingW == w && stagingH == h) return true;
            Rel(ref staging);
            D3D11_TEXTURE2D_DESC d = new D3D11_TEXTURE2D_DESC();
            d.Width = (uint)w; d.Height = (uint)h; d.MipLevels = 1; d.ArraySize = 1;
            d.Format = format;
            d.SampleDesc.Count = 1; d.SampleDesc.Quality = 0;
            d.Usage = D3D11_USAGE_STAGING;
            d.BindFlags = 0;
            d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            d.MiscFlags = 0;
            Guid iid = typeof(ID3D11Device).GUID;
            IntPtr devPtr;
            int hr = Marshal.QueryInterface(device, ref iid, out devPtr);
            if (hr < 0) { LastError = "ID3D11Device QI 0x" + hr.ToString("X8"); return false; }
            ID3D11Device d3d = (ID3D11Device)Marshal.GetObjectForIUnknown(devPtr);
            IntPtr tex;
            hr = d3d.CreateTexture2D(ref d, IntPtr.Zero, out tex);
            RelObj(d3d);
            Rel(ref devPtr);
            if (hr < 0 || tex == IntPtr.Zero) { LastError = "CreateTexture2D 0x" + hr.ToString("X8"); return false; }
            staging = tex; stagingW = w; stagingH = h;
            return true;
        }

        // Acquires the next desktop frame. When a frame with new content is available, copies it into dest (32bpp).
        // dest may be null or wrong size; it is (re)created as needed.
        public DxgiResult Acquire(uint timeoutMs, ref Bitmap dest, out bool contentChanged)
        {
            contentChanged = false;
            if (duplication == IntPtr.Zero) return DxgiResult.Failed;
            IDXGIOutputDuplication dup = null;
            IntPtr res = IntPtr.Zero;
            bool acquired = false;
            ID3D11DeviceContext dc = null;
            IntPtr dcPtr = IntPtr.Zero;
            try
            {
                dup = (IDXGIOutputDuplication)Marshal.GetObjectForIUnknown(duplication);
                DXGI_OUTDUPL_FRAME_INFO info;
                int hr = dup.AcquireNextFrame(timeoutMs, out info, out res);
                if (hr == DXGI_ERROR_WAIT_TIMEOUT) return DxgiResult.Timeout;
                if (hr < 0)
                {
                    LastError = "AcquireNextFrame 0x" + hr.ToString("X8");
                    if (hr == DXGI_ERROR_ACCESS_LOST || hr == DXGI_ERROR_ACCESS_DENIED || hr == DXGI_ERROR_SESSION_DISCONNECTED || hr == DXGI_ERROR_INVALID_CALL)
                        return DxgiResult.Lost;
                    return DxgiResult.Failed;
                }
                acquired = true;
                LastAccumulatedFrames = info.AccumulatedFrames;
                LastMetadataBytes = info.TotalMetadataBufferSize;
                bool signal = info.AccumulatedFrames > 0 || info.TotalMetadataBufferSize > 0 || dest == null;
                if (!signal || res == IntPtr.Zero) return DxgiResult.Frame;

                Guid iidTex = typeof(ID3D11Texture2D).GUID;
                IntPtr texPtr;
                hr = Marshal.QueryInterface(res, ref iidTex, out texPtr);
                if (hr < 0 || texPtr == IntPtr.Zero) { LastError = "Texture QI 0x" + hr.ToString("X8"); return DxgiResult.Failed; }
                try
                {
                    ID3D11Texture2D tex = (ID3D11Texture2D)Marshal.GetObjectForIUnknown(texPtr);
                    D3D11_TEXTURE2D_DESC td;
                    tex.GetDesc(out td);
                    RelObj(tex);
                    int w = (int)td.Width, h = (int)td.Height;
                    if (td.Format != DXGI_FORMAT_B8G8R8A8_UNORM)
                    {
                        LastError = "unsupported format " + td.Format;
                        return DxgiResult.Failed;
                    }
                    if (!EnsureStaging(w, h, td.Format)) return DxgiResult.Failed;

                    Guid iidCtx = typeof(ID3D11DeviceContext).GUID;
                    hr = Marshal.QueryInterface(context, ref iidCtx, out dcPtr);
                    if (hr < 0) { LastError = "context QI 0x" + hr.ToString("X8"); return DxgiResult.Failed; }
                    dc = (ID3D11DeviceContext)Marshal.GetObjectForIUnknown(dcPtr);
                    dc.CopyResource(staging, texPtr);
                    D3D11_MAPPED_SUBRESOURCE map;
                    hr = dc.Map(staging, 0, D3D11_MAP_READ, 0, out map);
                    if (hr < 0) { LastError = "Map 0x" + hr.ToString("X8"); return DxgiResult.Failed; }
                    try
                    {
                        if (dest == null || dest.Width != w || dest.Height != h)
                        {
                            if (dest != null) dest.Dispose();
                            dest = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                        }
                        BitmapData bd = dest.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                        try
                        {
                            int rowBytes = w * 4;
                            if ((int)map.RowPitch == bd.Stride)
                            {
                                CopyMemory(bd.Scan0, map.pData, (UIntPtr)(rowBytes * h > bd.Stride * h ? bd.Stride * h : rowBytes * h));
                            }
                            else
                            {
                                for (int y = 0; y < h; y++)
                                {
                                    IntPtr s = IntPtr.Add(map.pData, y * (int)map.RowPitch);
                                    IntPtr d = IntPtr.Add(bd.Scan0, y * bd.Stride);
                                    CopyMemory(d, s, (UIntPtr)rowBytes);
                                }
                            }
                        }
                        finally { dest.UnlockBits(bd); }
                    }
                    finally { dc.Unmap(staging, 0); }
                    Width = w; Height = h;
                    contentChanged = true;
                    return DxgiResult.Frame;
                }
                finally { Rel(ref texPtr); }
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                return DxgiResult.Lost;
            }
            finally
            {
                if (acquired && dup != null) { try { dup.ReleaseFrame(); } catch { } }
                Rel(ref res);
                RelObj(dup);
                RelObj(dc);
                if (dcPtr != IntPtr.Zero) { try { Marshal.Release(dcPtr); } catch { } }
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);

        public void Dispose()
        {
            Rel(ref staging);
            stagingW = stagingH = 0;
            Rel(ref duplication);
            Rel(ref context);
            Rel(ref device);
        }
    }
}
