"""Locate independent panned guitars and reconstruct their stereo images.

The pan parameter is (R-L)/(R+L) for a coherent source. Direct sources
are unmixed exactly. Reverberant sources use a regularised, local stereo
Wiener estimate. Each branch returns one source; the complement is always
the other one, so summing both restores the input.
"""
from dataclasses import dataclass

import numpy as np
from scipy import fft
from scipy.ndimage import gaussian_filter1d, uniform_filter, median_filter
from scipy.signal import find_peaks, windows


@dataclass
class Plan:
    left: float
    right: float
    diffuse: float = 0.
    times: object = None
    curves: object = None
    evidence: float = 0.

    def caption(self):
        if self.times is not None:
            return "双吉他 · 跟随左右声像变化"
        if self.diffuse:
            return "双吉他 · 按频段分离，保留立体声"
        return "双吉他 · 独立声像"


def _scan(x, rate):
    """Look for stable directions, not just a high stereo difference signal."""
    size = 2048 if rate < 32000 else 4096
    if len(x) < size*2:
        return None
    hop = size//4
    starts = np.arange(0,len(x)-size+1,hop)
    taper = windows.hann(size,sym=False).astype("f")
    band = slice(round(73*size/rate), round(5600*size/rate))
    # Time update every four hops with a fine histogram for static pans.
    sessions = np.zeros((1+(len(starts)-1)//4,201),"f")
    fine = np.zeros(4001)
    stats = np.zeros(5)
    frames = np.lib.stride_tricks.sliding_window_view(x,size,axis=0)[::hop]
    for j in range(0,len(starts),96):
        block = frames[j:j+96]
        z = fft.rfft(block*taper,axis=2)[:,:,band]
        l,r = z[:,0],z[:,1]
        a,b = np.abs(l),np.abs(r)
        energy = a*a+b*b
        cross = l*np.conj(r)
        den = 1/(energy+1e-15)
        pan = (b-a)/(a+b+1e-10)
        # A mono take sent to both channels with different gains has the
        # same phase on both. Reject anti-phase ambience and background hiss.
        im = cross.imag*den
        phase = np.abs(im)+np.maximum(0,-cross.real*den)
        strength = energy**.45
        strength[energy < np.maximum(energy.max(1,keepdims=True)*1.e-4,1.e-10)] = 0
        w = strength*np.exp(-(phase/.037)**2)
        idx = np.rint(pan*100).astype(np.int32)+100
        rows = (np.arange(len(block))//4)[:,None]*201
        offset = j//4
        count = (len(block)+3)//4
        votes = np.bincount((idx+rows).ravel(),w.ravel(),minlength=count*201)
        sessions[offset:offset+count] = votes.reshape(-1,201)
        centers = np.rint(pan*2000).astype(np.int32)+2000
        fine += np.bincount(centers.ravel(),(w*np.exp(-(phase/.009)**2)).ravel(),minlength=4001)
        axis = (b*b-a*a)*den
        stats += (strength.sum(),(strength*axis).sum(),(strength*axis*axis).sum(),
                  (strength*im).sum(),(strength*im*im).sum())
    if not stats[0] or sessions.sum()<1.e-8:
        return None
    _,d,d2,v,v2=stats/stats[0]
    ratio=max(0.,d2-d*d)/max(1e-8,4*(v2-v*v))
    return sessions,fine,ratio,stats[0],4*hop/rate


def _peaks(hist, sigma=1.75):
    curve=gaussian_filter1d(hist,sigma)
    indices=find_peaks(np.r_[0,curve,0],distance=13,prominence=.011*curve.max())[0]-1
    return sorted(indices,key=lambda i:-curve[i])


def _mode(fine,idx):
    i=idx*20
    lo=max(0,i-74)
    hi=min(4001,i+75)
    peak=lo+int(np.argmax(gaussian_filter1d(fine[lo:hi],2)))
    left,right=max(0,peak-7),min(4001,peak+8)
    window=fine[left:right]
    if not window.sum():
        return (idx-100)/100,0.
    density=window.sum()/max(1.e-15,fine[lo:hi].sum())
    if peak in (0,4000) and fine[peak]>.35*window.sum():
        return peak/2000-1,density
    if density<.29:
        return (idx-100)/100,density
    return float(np.average(np.arange(left,right),weights=window)/2000-1),density


def _motion(hist,dt):
    """Only follow peaks supported by several adjacent time spans."""
    if len(hist)<12:
        return None
    weights=hist.sum(1)
    active=weights>max(1e-9,np.percentile(weights,90)*.018)
    if active.sum()<8:
        return None
    local=gaussian_filter1d(hist,.9,axis=0)
    smooth=gaussian_filter1d(local,1.5,axis=1)
    cols=np.arange(201)
    paths=[]
    change=[]
    valid=[]
    for side in (-1,1):
        region=(cols-100)*side>=5
        band=smooth*region
        peak=band.argmax(axis=1)
        rank=np.arange(len(hist))
        primary=band[rank,peak]
        background=gaussian_filter1d(band,9,axis=1)[rank,peak]
        ok=(primary>1.9*background)&(primary>.025*smooth.max(1))&active
        if ok.sum()<max(4,.13*active.sum()):
            return None
        centre=(np.abs(cols-peak[:,None])<=3)
        window=local*centre
        p=(((window*cols).sum(1)/(window.sum(1)+1.e-12))-100)*.01
        # Discard isolated peaks that disagree with both neighbours.
        idx=np.flatnonzero(ok)
        prev=np.r_[False,np.abs(np.diff(p[idx]))<.068]
        nxt=np.r_[np.abs(np.diff(p[idx]))<.068,False]
        idx=idx[prev|nxt]
        if len(idx)<4:
            return None
        valid.append(idx)
        pl=np.interp(rank,idx,p[idx])
        pl=median_filter(pl,3,mode='nearest')
        paths.append(pl)
        anchor=np.median(pl[idx])
        change.append(np.percentile(np.abs(pl[idx]-anchor),80))
    if max(change)<.083 or np.min(paths[1]-paths[0])<.16:
        return None
    return (np.arange(len(hist))+.875)*dt,np.array(paths)


def _refine(fine,seed):
    centre=seed
    for radius in (60.,32.,16.,8.,4.,2.):
        lo=max(0,int(centre-2.5*radius))
        hi=min(4001,int(centre+2.5*radius)+1)
        points=np.arange(lo,hi)
        w=fine[lo:hi]*np.exp(-.5*((points-centre)/radius)**2)
        if w.sum()>0:
            centre=np.average(points,weights=w)
    return float(centre/2000.-1)


def _effect_copy(x,rate):
    """Recognise one performance sent through a fixed stereo effect.

    A pair of nearby pans also has high coherence. Require a nontrivial
    repeatable *phase* response across time, or a delayed waveform match.
    """
    width=16384 if rate<32000 else 32768
    if len(x)<width:
        return False
    starts=np.linspace(0,len(x)-width,min(96,1+len(x)//(width//2)),dtype=int)
    window=windows.hann(width,sym=False).astype("f")
    band=slice(round(75*width/rate),round(5600*width/rate))
    spectra=np.zeros((width//2+1,2),dtype=np.float64)
    cross=np.zeros(len(spectra),dtype=np.complex128)
    for start in range(0,len(starts),12):
        block=np.stack([x[k:k+width] for k in starts[start:start+12]])
        z=fft.rfft(block*window[None,:,None],axis=1)
        spectra+=np.sum(np.abs(z)**2,axis=0)
        cross+=np.sum(z[:,:,0]*z[:,:,1].conj(),axis=0)
    denom=np.sqrt(spectra[:,0]*spectra[:,1])
    if denom.max()<1.e-8:
        return False
    c=cross/np.maximum(denom,denom.max()*1.e-9)
    weight=np.sqrt(denom[band])
    if weight.sum()<1.e-9:
        return False
    phase=float(np.average(np.abs(c[band].imag),weights=weight))
    if phase<.11:
        return False
    coherence=float(np.average(np.abs(c[band])**2,weights=weight))
    if len(starts)>=5 and coherence>.945:
        return True
    # Long delays can reduce coherence at the window boundaries. Confirm
    # a non-zero GCC-PHAT peak by waveform agreement away from the edges.
    if phase<.30:
        return False
    lag=int(round(rate*.16))
    corr=fft.irfft(c)
    allowed=np.r_[corr[-lag:-2],corr[3:lag+1]]
    if not len(allowed):
        return False
    k=int(np.argmax(np.abs(allowed)))
    offset=k-lag if k<lag-2 else 3+k-(lag-2)
    a=x[max(0,offset):len(x)+min(0,offset),0]
    b=x[max(0,-offset):len(x)-max(0,offset),1]
    if len(a)<rate*.25:
        return False
    a,b=a[::4],b[::4]
    ab=np.sum(a*b,dtype=np.float64)
    aa=np.sum(a*a,dtype=np.float64)
    bb=np.sum(b*b,dtype=np.float64)
    return bool(aa*bb>0 and ab*ab>.90*aa*bb)


def analyse(x,rate,force=False):
    plan=_directions(x,rate,force)
    if plan is not None and not force and _effect_copy(x,rate):
        return None
    return plan


def _directions(x,rate,force=False):
    data=_scan(x,rate)
    if data is None:
        return None
    hist,fine,ratio,total,interval=data
    density=hist.sum()/total
    summed=hist.sum(0)
    peaks=_peaks(summed)
    if not peaks:
        return None
    # With wide stereo processors phase can be almost diffuse. Only take
    # this path when both outer directions are populated and the channels
    # have independent energy. Keep the side information in the exports.
    if density<.105 and min(summed[:20].sum(),summed[-20:].sum())>.032*summed.sum():
        left,right=x[::4].T
        power1,power2=np.sum(left*left),np.sum(right*right)
        joint=np.sqrt(power1*power2)
        if joint>1.e-10 and min(power1,power2)>.32*max(power1,power2) and abs(np.sum(left*right))<.55*joint:
            return Plan(-1.,1.,diffuse=.65,evidence=ratio)
    dominant=peaks[0]
    secondary=next((i for i in peaks[1:] if abs(i-dominant)>=17),None)
    direct_mass=sum(summed[max(0,i-5):i+6].sum() for i in peaks[:2])/summed.sum()
    if ratio>2.55 and density>.21 and direct_mass<.73 and len(peaks)>=2:
        motion=_motion(hist,interval)
        if motion is not None:
            times,curves=motion
            return Plan(*np.median(curves,axis=1),times=times,curves=curves,evidence=ratio)
    if secondary is None and ratio>2.48:
        # A quiet part may disappear in the global histogram. Give quiet
        # frames an equal vote, but require a local mode away from the first.
        normalised=(hist/np.maximum(hist.sum(1,keepdims=True),hist.sum(1).max()*.005)).sum(0)
        alternatives=_peaks(normalised,2.)
        secondary=next((i for i in alternatives if abs(i-dominant)>=19),None)
        if secondary is None:
            side=np.arange(201)-100
            mask=side*np.sign(dominant-100)<-8
            curve=gaussian_filter1d(normalised,4.)
            idx=int(np.argmax(curve*mask))
            if curve[idx]>.015*curve.max() and abs(idx-dominant)>.26*100 and mask[idx]:
                secondary=idx
    if secondary is None:
        return None
    low,high=sorted([dominant,secondary])
    p,focus1=_mode(fine,low)
    q,focus2=_mode(fine,high)
    if q-p<.155:
        return None
    def weight(i):
        return hist[:,max(0,i-4):i+5].sum(1)
    first,second=weight(low),weight(high)
    mass=min(first.sum(),second.sum())/summed.sum()
    share=hist.sum(1)
    common=np.sum((first>.01*share)&(second>.01*share)&(share>share.max()*.005))
    precise=(first.sum()+second.sum())/summed.sum()
    sharp=min(focus1,focus2)
    if (ratio>2.1 and mass>.004 and common>=2 and
            (sharp>.30 or (precise>.54 and (sharp>.186 or max(focus1,focus2)>.50) and density>.28))):
        p,q=(_refine(fine,i*20) for i in (low,high))
        if q-p>=.145:
            return Plan(-1. if p<-.98 else p,1. if q>.98 else q,evidence=ratio)
    if (not force and (ratio<1.19 or (mass<.043 and ratio<2.52) or common<max(3,len(hist)*.05))):
        return None
    if not force and (q-p<.25 or (p*q>0 and abs(p+q)>.45 and mass<.08)):
        return None
    return Plan(p,q,diffuse=.065,evidence=ratio)


def _wiener(l,r,p,q,noise):
    # Residual energy perpendicular to the other pan is a proxy for
    # target power. Smooth it across neighbouring bins before inversion.
    u,v=1-p,1+p
    j,k=1-q,1+q
    e1=np.abs(j*r-k*l)**2/(j*j+k*k)
    e2=np.abs(u*r-v*l)**2/(u*u+v*v)
    total=e1+e2
    weight=e1/(total+1.e-12)
    mag=np.sqrt(total)
    local=uniform_filter(weight*mag,(5,3))
    side=uniform_filter(mag,(5,3))
    weight=np.clip(.4*weight+.6*local/np.maximum(1.e-9,side),0,1)
    a1=weight*weight
    a2=(1-weight)**2
    A,B,D=u*u+noise,u*v,v*v+noise
    E,F,G=j*j+noise,j*k,k*k+noise
    a=A*a1+E*a2
    b=B*a1+F*a2
    c=D*a1+G*a2
    scale=a1/np.maximum(1.e-12,a*c-b*b)
    x=scale*((A*c-B*b)*l+(B*a-A*b)*r)
    y=scale*((B*c-D*b)*l+(D*a-B*b)*r)
    return np.stack([x,y],axis=1)


def _room(x,rate,plan,offset):
    size=2048 if rate<32000 else 4096
    hop=size//4
    # Absolute position fixes the STFT lattice across long file blocks.
    pad=size//2+offset%hop
    data=np.pad(x,((pad,size//2),(0,0)))
    frames=np.lib.stride_tricks.sliding_window_view(data,size,axis=0)[::hop]
    taper=np.sqrt(windows.hann(size,sym=False)).astype("f")
    out=np.zeros_like(data)
    for start in range(0,len(frames),96):
        lo,hi=max(0,start-2),min(len(frames),start+98)
        z=fft.rfft(frames[lo:hi]*taper,axis=-1)
        masked=_wiener(z[:,0],z[:,1],plan.left,plan.right,plan.diffuse)
        y=fft.irfft(masked[start-lo:start+96-lo],axis=-1)*(.5*taper)
        for i,row in enumerate(y,start):
            out[i*hop:i*hop+size]+=row.T
    return out[pad:pad+len(x)]


def render(x,rate,plan,offset=0):
    """First stereo image; x minus this image is the second one."""
    if plan.diffuse:
        return _room(x,rate,plan,offset)
    if plan.times is None:
        p,q=plan.left,plan.right
    else:
        times=(np.arange(len(x))+offset)/rate
        p,q=[np.interp(times,plan.times,v).astype("f") for v in plan.curves]
    left=((1+q)*x[:,0]-(1-q)*x[:,1])/(2*(q-p))
    return np.stack([(1-p)*left,(1+p)*left],axis=1).astype('f',copy=False)


def traces(x,rate,plan):
    a=np.empty(len(x),'f')
    b=np.empty_like(a)
    step=12*rate
    for start in range(0,len(x),step):
        end=min(len(x),start+step)
        lo=max(0,start-8192)
        hi=min(len(x),end+8192)
        first=render(x[lo:hi],rate,plan,lo)[start-lo:end-lo]
        a[start:end]=first.mean(axis=1)
        b[start:end]=(x[start:end]-first).mean(axis=1)
    return a,b
