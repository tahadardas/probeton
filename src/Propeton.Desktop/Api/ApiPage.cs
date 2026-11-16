namespace Propeton.Desktop.Api;

/// <summary>Static mobile page. It holds no data: it reads the token from the address (?key=) and fetches the read-only endpoints. Values are written with textContent only.</summary>
public static class ApiPage
{
    public const string Html = """
<!doctype html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Propeton Next</title>
<style>body{font-family:Segoe UI,Tahoma,sans-serif;margin:0;background:#101820;color:#e8eef3}header{padding:14px 16px;background:#16222e;font-size:20px;font-weight:700}
.c{margin:12px;padding:14px;border-radius:12px;background:#1b2a38}.c h2{margin:0 0 8px;font-size:16px;color:#8fb7d8}.row{display:flex;justify-content:space-between;padding:4px 0;border-bottom:1px solid #26384a}
.ok{color:#5fd08a}.bad{color:#ff7b72}.warn{color:#f0b429}small{color:#8da2b3}</style></head><body>
<header>Propeton Next <small id="t"></small></header>
<div class="c"><h2>المعمل</h2><div id="st"></div></div>
<div class="c"><h2>السيلوهات (تقدير دفتري)</h2><div id="si"></div></div>
<div class="c"><h2>تنبيهات فعّالة</h2><div id="no"></div></div>
<div class="c"><h2>الصيانة المستحقة</h2><div id="ma"></div></div>
<div class="c"><h2>صبّات اليوم</h2><div id="ba"></div></div>
<script>
var key=new URLSearchParams(location.search).get('key')||'';
function row(box,a,b,cls){var d=document.createElement('div');d.className='row';var x=document.createElement('span');x.textContent=a;var y=document.createElement('span');y.textContent=b;if(cls)y.className=cls;d.appendChild(x);d.appendChild(y);box.appendChild(d);}
function get(p){return fetch(p,{headers:{Authorization:'Bearer '+key}}).then(function(r){if(!r.ok)throw new Error(r.status);return r.json();});}
function fill(id){var b=document.getElementById(id);while(b.firstChild)b.removeChild(b.firstChild);return b;}
function load(){
get('/api/v1/status').then(function(s){var b=fill('st');row(b,'الاتصال بالـPLC',s.plcConnected?'متصل':'غير متصل',s.plcConnected?'ok':'bad');row(b,'المرحلة',s.phase);row(b,'التقدم',Math.round(s.progressPercent)+'%');row(b,'رسالة',s.message);document.getElementById('t').textContent=new Date(s.time).toLocaleTimeString();}).catch(function(){var b=fill('st');row(b,'خطأ','تحقق من المفتاح','bad');});
get('/api/v1/silos').then(function(s){var b=fill('si');s.silos.forEach(function(x){row(b,'سيلو '+x.silo,x.balanceTons.toFixed(2)+' طن'+(x.batchesLeft===null?'':' — ≈'+x.batchesLeft+' صبّة'),x.batchesLeft!==null&&x.batchesLeft<5?'warn':'');});}).catch(function(){});
get('/api/v1/notifications').then(function(s){var b=fill('no');if(!s.items.length)row(b,'لا شيء','','ok');s.items.forEach(function(x){row(b,x.title,x.severity,x.severity==='Critical'?'bad':x.severity==='Warning'?'warn':'');});}).catch(function(){});
get('/api/v1/maintenance/due').then(function(s){var b=fill('ma');if(!s.items.length)row(b,'لا شيء','','ok');s.items.forEach(function(x){row(b,x.equipment+' — '+x.task,x.detail,x.state==='Overdue'?'bad':'warn');});}).catch(function(){});
get('/api/v1/batches/today').then(function(s){var b=fill('ba');row(b,'عدد الصبّات',String(s.batches));row(b,'الحجم م³',String(s.volumeM3));}).catch(function(){});
}
load();setInterval(load,5000);
</script></body></html>
""";
}
