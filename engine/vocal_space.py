"""Identify stable pan positions and unmix a small stereo vocal ensemble."""
from contextlib import ExitStack
import numpy as np
import soundfile as sf
from scipy import fft
from scipy.ndimage import gaussian_filter1d, uniform_filter
from scipy.signal import windows


def positions(x, rate):
    """Find narrow peaks of coherent stereo ratios, ignoring diffuse reverb."""
    width = 4096
    if x.shape[1] != 2 or len(x)<width:
        return None
    win = windows.hann(width,sym=False).astype('f')
    probes = np.linspace(0,len(x)-width,min(1800,1+len(x)//1024),dtype=int)
    band = slice(round(95*width/rate),round(6500*width/rate))
    hist, coverage, total = np.zeros(401), np.zeros(401), 0.
    for start in range(0,len(probes),72):
        samples = np.stack([x[t:t+width] for t in probes[start:start+72]])
        left,right = fft.rfft(samples*win[None,:,None],axis=1)[:,band].transpose(2,0,1)
        mid = left+right
        ratio = (right-left)*mid.conj()/(np.abs(mid)**2+1e-10)
        weight = np.abs(mid)**1.4
        total += weight.sum()
        weight *= np.exp(-.5*(ratio.imag/.055)**2)*(np.abs(ratio.real)<=1.02)
        bins = np.rint(200*(np.clip(ratio.real,-1,1)+1)).astype(int)
        for indices, values in zip(bins,weight):
            row = np.bincount(indices,weights=values,minlength=401)
            hist += row
            coverage += row>max(1e-6,row.sum()*.03)
    if total<=0 or hist.sum()<total*.23:
        return None
    smooth = gaussian_filter1d(hist,3)
    candidates = []
    for _ in range(4):
        k=int(smooth.argmax())
        zone = slice(max(0,k-9),min(401,k+10))
        if hist[zone].sum()<total*.045 or coverage[zone].sum()<max(3,len(probes)*.04):
            break
        pos = np.average(np.arange(401)[zone],weights=hist[zone])/200-1
        candidates.append(float(pos))
        smooth[max(0,k-48):min(401,k+49)] = 0
        if not smooth.any():
            break
    if len(candidates) not in (2,3):
        return None
    pans = np.sort(np.array(candidates,'f'))
    if pans[-1]-pans[0]<.36 or np.min(np.diff(pans))<.24:
        return None
    return pans


def _trio(x,pans):
    # Choose an energy prior per time/frequency bin. Project each estimate
    # onto the two observed complex channel constraints by weighted least squares.
    width,hop=4096,1024
    win=np.sqrt(windows.hann(width,sym=False)).astype('f')
    side=(x[:,1]-x[:,0])*.5
    data=np.stack([x.mean(axis=1),side])
    pad=np.pad(data,((0,0),(width//2,width//2)))
    frames=np.lib.stride_tricks.sliding_window_view(pad,width,axis=1)[:,::hop]
    out=np.zeros((3,pad.shape[1]),'f')
    p=pans[:,None,None]
    for start in range(0,frames.shape[1],72):
        mid,diff=fft.rfft(frames[:,start:start+72]*win)
        power=np.abs(mid)**2+np.abs(diff)**2+1e-16
        dist=np.abs(diff-p*mid)**2
        prior=(power/(dist+.0006*power))**1.5
        prior/=prior.sum(0)+1e-12
        local=uniform_filter(prior*power,size=(1,5,3))
        prior*=local+.002*power
        prior+=.00001*power
        prior/=prior.sum(0)+1e-20
        mean=(p*prior).sum(0)
        var=(prior*(p-mean)**2).sum(0)
        z=prior*(mid+(p-mean)*(diff-mean*mid)/np.maximum(1e-6,var))
        block=fft.irfft(z)*win*(2*hop/width)
        for i,part in enumerate(block.transpose(1,0,2),start):
            out[:,i*hop:i*hop+width]+=part
    return out[:,width//2:width//2+len(x)]


def write_pair_or_trio(path,stereo,pan=None,estimates=None,rate=44100):
    """Stream stereo stems. The sum in integer PCM is exactly the original WAV."""
    count=len(pan) if pan is not None else len(estimates)
    names=["人声 "+c+".wav" for c in "ABC"[:count]]
    with ExitStack() as group:
        files=[group.enter_context(sf.SoundFile(path.parent/name,'w',rate,2,subtype="PCM_16"))
               for name in names]
        for start in range(0,len(stereo),rate*10):
            end=min(len(stereo),start+rate*10)
            lo=max(0,start-8192)
            hi=min(len(stereo),end+8192)
            x=stereo[lo:hi]
            crop=slice(start-lo,end-lo)
            if pan is not None:
                if count==3:
                    parts=_trio(x,pan)[:,crop]
                else:
                    mid=x.mean(axis=1)
                    b=((x[:,1]-x[:,0])*.5-pan[0]*mid)/(pan[1]-pan[0])
                    parts=np.stack((mid-b,b))[:,crop]
                tracks=parts[:,:,None]*np.stack((1-pan,1+pan),axis=-1)[:,None,:]
            else:
                parts=estimates[:,lo:hi]
                if x.shape[1]==1 or np.array_equal(x[:,0],x[:,1]):
                    tracks=np.repeat(parts[:,crop,None],2,axis=2)
                else:
                    from duet_audio import project
                    center=x.mean(axis=1)
                    tracks=[project(x,np.stack((a,center-a)))[crop] for a in parts[:-1]]
            remaining=np.rint(x[crop]*32768).astype(np.int32)
            if remaining.shape[1]==1:
                remaining=np.repeat(remaining,2,axis=1)
            for i,writer in enumerate(files[:-1]):
                slots=count-i-1
                values=np.clip(np.rint(tracks[i]*32768),
                    np.maximum(-32768,remaining-32767*slots),
                    np.minimum(32767,remaining+32768*slots)).astype(np.int32)
                writer.write(values.astype(np.int16))
                remaining-=values
            files[-1].write(remaining.astype(np.int16))
    return names
