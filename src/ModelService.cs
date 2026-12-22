using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class ModelService {
    internal const string DefaultUrl="http://127.0.0.1:11434";
    internal const string DefaultName="openbmb/minicpm-v4.6:latest";
    internal readonly bool Compatible,Local,Automatic;
    internal bool Conversation;
    internal readonly string Address,Name,Key;
    internal string Label {get{return (Compatible?"兼容接口":"本机 Ollama")+"  ·  "+Name;}}
    internal static string Config {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Shijin","model.json");}}
    internal static ModelService Default(){return new ModelService(false,DefaultUrl,DefaultName,"");}
    internal ModelService(bool compatible,string address,string name,string key,bool? automatic=null){
        Compatible=compatible;
        Automatic=automatic??!compatible;
        Uri u;
        if(!Uri.TryCreate(address.Trim(),UriKind.Absolute,out u)||u.UserInfo!=""||u.Query!=""||u.Fragment!=""||
            (u.Scheme!="http"&&u.Scheme!="https")||u.Port<1)
            throw new InvalidDataException("请输入完整服务地址，不要在地址中填写密钥或参数。");
        Local=u.Host=="127.0.0.1" || u.Host=="[::1]" || u.Host=="localhost";
        if(!compatible && !Local)throw new InvalidDataException("本机 Ollama 仅允许本机地址。其他服务请选择兼容接口。");
        if(!Local && u.Scheme!="https")throw new InvalidDataException("外部接口请使用 HTTPS 地址。");
        string path=u.AbsoluteUri.TrimEnd('/');
        if(!compatible && path.EndsWith("/api",StringComparison.OrdinalIgnoreCase))path=path.Substring(0,path.Length-4);
        if(compatible){
            foreach(var suffix in new[]{"/chat/completions","/models"})
                if(path.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))path=path.Substring(0,path.Length-suffix.Length);
            if(path==u.GetLeftPart(UriPartial.Authority))path+="/v1";
        }
        Address=path;Name=name.Trim();Key=compatible?key.Trim():"";
        if(Name.Any(Char.IsControl)||Name.Length>240)throw new InvalidDataException("请检查模型名称。");
        if(Key.Any(Char.IsWhiteSpace)||Key.Any(Char.IsControl))throw new InvalidDataException("密钥中不能有空格或换行。");
    }
    public class Stored {public bool Compatible,Automatic,Conversation;public string Address,Name,ProtectedKey;}
    byte[] Entropy(){return Encoding.UTF8.GetBytes("Shijin/Model/"+Address);}
    internal void Save(string path=null){
        CheckName();
        path=path??Config;
        var dto=new Stored{Compatible=Compatible,Automatic=Automatic,Conversation=Conversation,Address=Address,Name=Name,
             ProtectedKey=Key==""?"":Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(Key),Entropy(),DataProtectionScope.CurrentUser))};
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(dto),Encoding.UTF8);
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static ModelService Load(string path=null){
        path=path??Config;
        if(!File.Exists(path))return Default();
        try{
            var dto=new JavaScriptSerializer().Deserialize<Stored>(File.ReadAllText(path));
            var service=new ModelService(dto.Compatible,dto.Address,dto.Name,"",dto.Automatic){Conversation=dto.Conversation};
            service.CheckName();
            if(!dto.Compatible||String.IsNullOrEmpty(dto.ProtectedKey))return service;
            string key=Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(dto.ProtectedKey),service.Entropy(),DataProtectionScope.CurrentUser));
            return new ModelService(true,dto.Address,dto.Name,key,dto.Automatic){Conversation=dto.Conversation};
        }catch(Exception){throw new InvalidDataException("无法读取大模型设置，请重新配置并保存。");}
    }
    void CheckName(){
        if(Name=="")throw new InvalidDataException("请选择或输入模型名称。");
        if(!Compatible && (Name.EndsWith(":cloud",StringComparison.OrdinalIgnoreCase)||Name.EndsWith("-cloud",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请选用已下载到本机的模型。");
    }
    internal static string Error(Exception e){
        if(e is InvalidDataException)return e.Message;
        var web=e as WebException;
        if(web!=null){
            var r=web.Response as HttpWebResponse;
            if(r!=null){
                int code=(int)r.StatusCode;
                if(code==401||code==403)return "授权失败，请检查 API 密钥和模型权限。";
                if(code==404)return "找不到接口或模型，请核对地址和模型名称。";
                if(code==429)return "请求过多或额度不足，请稍后再试。";
                return "模型服务返回 HTTP "+code+"，请检查服务和模型配置。";
            }
            if(web.Status==WebExceptionStatus.Timeout)return "模型响应超时，请稍后重试。";
            return "无法连接，请检查服务是否启动、地址和网络。";
        }
        return "无法读取模型回答，请检查接口类型和模型设置。";
    }
    Dictionary<string,object> Request(string suffix,object body,CancellationToken token){
        var json=new JavaScriptSerializer {MaxJsonLength=8388608};
        var req=(HttpWebRequest)WebRequest.Create(Address+suffix);
        req.AllowAutoRedirect=false;
        if(Local)req.Proxy=null;
        req.Timeout=req.ReadWriteTimeout=body==null?10000:90000;
        req.Method=body==null?"GET":"POST";
        if(Key!="")req.Headers[HttpRequestHeader.Authorization]="Bearer "+Key;
        using(token.Register(req.Abort)){
            try{
                token.ThrowIfCancellationRequested();
                if(body!=null){
                    byte[] data=Encoding.UTF8.GetBytes(json.Serialize(body));
                    req.ContentType="application/json; charset=utf-8";req.ContentLength=data.Length;
                    using(var stream=req.GetRequestStream())stream.Write(data,0,data.Length);
                }
                using(var response=(HttpWebResponse)req.GetResponse()){
                    if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidDataException("服务地址无效或发生重定向，请填写最终接口地址。");
                    using(var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8)){
                        var chars=new char[8192];int read;
                        var content=new StringBuilder();
                        while((read=reader.Read(chars,0,chars.Length))>0){
                            if(content.Length+read>json.MaxJsonLength)throw new InvalidDataException("服务返回内容过大。");
                            content.Append(chars,0,read);
                        }
                        return json.Deserialize<Dictionary<string,object>>(content.ToString());
                    }
                }
            }catch(WebException e){
                string message=Error(e);
                if(e.Response!=null)e.Response.Close();
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException(message);
            }
        }
    }
    static bool Remote(Dictionary<string,object> info){
        return info.ContainsKey("remote_host") || info.ContainsKey("remote_model");
    }
    internal string[] Models(CancellationToken token){
        var all=Request(Compatible?"/models":"/api/tags",null,token);
        string field=Compatible?"id":"name";
        return ((IEnumerable)all[Compatible?"data":"models"]).OfType<Dictionary<string,object>>()
            .Where(x=>x.ContainsKey(field)&&(Compatible||!Remote(x))).Select(x=>Convert.ToString(x[field]))
            .Where(x=>x!="" && x.Length<=240 && !x.Any(Char.IsControl)).Distinct().OrderBy(x=>x).ToArray();
    }
    internal string Ask(string prompt,CancellationToken token,string[] options=null){
        CheckName();
        return Complete(new object[]{new{role="user",content=prompt}},token,options,false);
    }
    internal string Chat(object[] messages,CancellationToken token){
        CheckName();
        return Complete(messages,token,null,true);
    }
    string Complete(object[] messages,CancellationToken token,string[] options,bool chat){
        Dictionary<string,object> reply;
        if(Compatible){
            var data=Request("/chat/completions",new {model=Name,messages=messages,stream=false},token);
            reply=((IEnumerable)data["choices"]).OfType<Dictionary<string,object>>().First();
        }else{
            if(Remote(Request("/api/show",new{model=Name},token)))throw new InvalidDataException("检测到远程模型，本机模式不会发送材料。");
            var body=new Dictionary<string,object>{{"model",Name},{"messages",messages},{"stream",false},{"think",false},
                {"options",new {temperature=0,num_ctx=chat?8192:4096,num_predict=chat?900:options==null?160:50}}};
            if(options!=null)body["format"]=new{type="object",properties=new{step=new{type="string",@enum=options}},required=new[]{"step"}};
            reply=Request("/api/chat",body,token);
        }
        string answer=Convert.ToString(((Dictionary<string,object>)reply["message"])["content"]).Trim();
        if(answer=="")throw new InvalidDataException("模型没有返回文字，请检查模型配置。");
        return answer;
    }
    internal void Test(CancellationToken token){
        Ask("这是连接测试。请只回复：你好。",token);
    }
}
