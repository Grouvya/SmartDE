using System;
using System.Collections.Generic;

namespace GrouvyaDesktop.Services
{
    public static class WebWallpaperPresets
    {
        public static readonly string[] PresetNames =
        {
            "Matrix Rain",
            "Starfield Warp",
            "Neon Particle Mesh",
            "Aurora Silk Waves",
            "Minimal Live Clock"
        };

        public static string? TryResolvePreset(string source)
        {
            if (string.IsNullOrWhiteSpace(source) || !source.StartsWith("preset:", StringComparison.OrdinalIgnoreCase))
                return null;
            string name = source.Substring(7).Trim();
            return GetPresetHtml(name);
        }

        public static string GetPresetHtml(string name)
        {
            return name switch
            {
                "Matrix Rain" => MatrixRainHtml,
                "Starfield Warp" => StarfieldWarpHtml,
                "Neon Particle Mesh" => ParticleMeshHtml,
                "Aurora Silk Waves" => AuroraWavesHtml,
                "Minimal Live Clock" => MinimalClockHtml,
                _ => StarfieldWarpHtml
            };
        }

        private const string MatrixRainHtml = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><style>
html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#05080b;}
canvas{display:block;width:100%;height:100%;}
</style></head><body><canvas id='c'></canvas><script>
var c=document.getElementById('c'),x=c.getContext('2d'),chars='01アイウエオカキクケコサシスセソタチツテトナニヌネノ';
function rs(){c.width=window.innerWidth;c.height=window.innerHeight;}
rs();window.addEventListener('resize',rs);
var fs=16,cols=Math.floor(window.innerWidth/fs),drops=[];
for(var i=0;i<cols;i++)drops[i]=Math.random()*-50;
function draw(){
  x.fillStyle='rgba(5,8,11,0.08)';x.fillRect(0,0,c.width,c.height);
  x.fillStyle='#22c55e';x.font=fs+'px Consolas,monospace';
  cols=Math.floor(c.width/fs);
  for(var i=0;i<cols;i++){
    var t=chars.charAt(Math.floor(Math.random()*chars.length));
    x.fillText(t,i*fs,(drops[i]||0)*fs);
    if((drops[i]||0)*fs>c.height&&Math.random()>0.975)drops[i]=0;
    drops[i]=(drops[i]||0)+1;
  }
  requestAnimationFrame(draw);
}
draw();
</script></body></html>";

        private const string StarfieldWarpHtml = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><style>
html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#030712;}
canvas{display:block;width:100%;height:100%;}
</style></head><body><canvas id='c'></canvas><script>
var c=document.getElementById('c'),x=c.getContext('2d'),stars=[];
function rs(){c.width=window.innerWidth;c.height=window.innerHeight;}
rs();window.addEventListener('resize',rs);
for(var i=0;i<260;i++)stars.push({x:(Math.random()-0.5)*2,y:(Math.random()-0.5)*2,z:Math.random()});
function draw(){
  x.fillStyle='rgba(3,7,18,0.28)';x.fillRect(0,0,c.width,c.height);
  var cx=c.width/2,cy=c.height/2;
  for(var i=0;i<stars.length;i++){
    var s=stars[i];s.z-=0.004;
    if(s.z<=0.01){s.x=(Math.random()-0.5)*2;s.y=(Math.random()-0.5)*2;s.z=1;}
    var px=cx+(s.x/s.z)*cx,py=cy+(s.y/s.z)*cy,r=(1-s.z)*2.8;
    x.fillStyle='rgba(186,230,253,'+(1-s.z)+')';
    x.beginPath();x.arc(px,py,r,0,6.283);x.fill();
  }
  requestAnimationFrame(draw);
}
draw();
</script></body></html>";

        private const string ParticleMeshHtml = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><style>
html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:linear-gradient(135deg,#0f172a,#1e1b4b);}
canvas{display:block;width:100%;height:100%;}
</style></head><body><canvas id='c'></canvas><script>
var c=document.getElementById('c'),x=c.getContext('2d'),pts=[];
function rs(){c.width=window.innerWidth;c.height=window.innerHeight;}
rs();window.addEventListener('resize',rs);
for(var i=0;i<75;i++)pts.push({x:Math.random()*c.width,y:Math.random()*c.height,vx:(Math.random()-0.5)*0.8,vy:(Math.random()-0.5)*0.8});
function draw(){
  x.clearRect(0,0,c.width,c.height);
  for(var i=0;i<pts.length;i++){
    var p=pts[i];p.x+=p.vx;p.y+=p.vy;
    if(p.x<0||p.x>c.width)p.vx*=-1;if(p.y<0||p.y>c.height)p.vy*=-1;
    x.fillStyle='#38bdf8';x.beginPath();x.arc(p.x,p.y,2.2,0,6.283);x.fill();
    for(var j=i+1;j<pts.length;j++){
      var q=pts[j],dx=p.x-q.x,dy=p.y-q.y,d=Math.sqrt(dx*dx+dy*dy);
      if(d<140){
        x.strokeStyle='rgba(56,189,248,'+(1-d/140)*0.45+')';
        x.lineWidth=1;x.beginPath();x.moveTo(p.x,p.y);x.lineTo(q.x,q.y);x.stroke();
      }
    }
  }
  requestAnimationFrame(draw);
}
draw();
</script></body></html>";

        private const string AuroraWavesHtml = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><style>
html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#070b14;}
canvas{display:block;width:100%;height:100%;}
</style></head><body><canvas id='c'></canvas><script>
var c=document.getElementById('c'),x=c.getContext('2d'),t=0;
function rs(){c.width=window.innerWidth;c.height=window.innerHeight;}
rs();window.addEventListener('resize',rs);
var cols=['rgba(56,189,248,0.22)','rgba(167,139,250,0.20)','rgba(52,211,153,0.18)'];
function draw(){
  t+=0.012;x.fillStyle='rgba(7,11,20,0.18)';x.fillRect(0,0,c.width,c.height);
  for(var k=0;k<3;k++){
    x.beginPath();x.moveTo(0,c.height);
    for(var px=0;px<=c.width;px+=24){
      var py=c.height*0.52+Math.sin(px*0.004+t+k*1.4)*70+Math.cos(px*0.009-t*0.7+k)*35;
      x.lineTo(px,py);
    }
    x.lineTo(c.width,c.height);x.closePath();x.fillStyle=cols[k];x.fill();
  }
  requestAnimationFrame(draw);
}
draw();
</script></body></html>";

        private const string MinimalClockHtml = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><style>
html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:radial-gradient(circle at 50% 45%,#1e293b,#090d16);display:flex;align-items:center;justify-content:center;font-family:'Segoe UI Variable Display','Segoe UI',sans-serif;color:#f8fafc;}
.wrap{text-align:center;}
.time{font-size:112px;font-weight:700;letter-spacing:-3px;text-shadow:0 8px 32px rgba(56,189,248,0.25);}
.date{font-size:22px;color:#94a3b8;margin-top:8px;letter-spacing:2px;text-transform:uppercase;}
</style></head><body><div class='wrap'><div class='time' id='tm'>00:00</div><div class='date' id='dt'></div></div><script>
function tick(){
  var d=new Date(),h=('0'+d.getHours()).slice(-2),m=('0'+d.getMinutes()).slice(-2),s=('0'+d.getSeconds()).slice(-2);
  document.getElementById('tm').textContent=h+':'+m+':'+s;
  document.getElementById('dt').textContent=d.toDateString();
}
tick();setInterval(tick,1000);
</script></body></html>";
    }
}
