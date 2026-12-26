using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;

namespace RiffDesk {
    // Only trust settings local to this installation. A .riff project cannot
    // choose the Python interpreter or override the path to an analysis script.
    static class RuntimePaths {
        static string Home {get{return AppDomain.CurrentDomain.BaseDirectory;}}
        static string Get(string key){
            string env=Environment.GetEnvironmentVariable(key);
            if(!String.IsNullOrWhiteSpace(env))return env;
            var config=Path.Combine(Home,"runtime.local");
            if(!File.Exists(config))return null;
            var setting=File.ReadLines(config).FirstOrDefault(x=>x.StartsWith(key+"=",StringComparison.OrdinalIgnoreCase));
            return setting==null?null:setting.Substring(key.Length+1).Trim();
        }
        public static string Python(bool preferGpu){
            string cpu=Get("RIFFDESK_PYTHON");
            string gpu=Get("RIFFDESK_GPU_PYTHON");
            string venv=Path.Combine(Home,".venv","Scripts","python.exe");
            string user=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Programs\Python\Python312\python.exe");
            string[] candidates=preferGpu?new[]{gpu,cpu,venv,user}:new[]{cpu,venv,user,gpu};
            var match=candidates.FirstOrDefault(p=>!String.IsNullOrWhiteSpace(p) && Path.IsPathRooted(p) && File.Exists(p));
            if(match==null)throw new FileNotFoundException("请在 RiffDesk 目录运行 Install-Audio.cmd，安装离线音频组件。");
            return match;
        }
        public static string ModelDir {get{return Get("RIFFDESK_MODELS")??Path.Combine(Home,"扒谱组件");}}
        public static bool Installed(string name){return File.Exists(Path.Combine(ModelDir,name));}
        public static bool HasKit {get{return Installed(@"DrumSep\drumsep.npz");}}
        public static bool HasVocalModel {
            get{
                string prefix=Path.Combine(Get("RIFFDESK_VOCAL_MODELS")??ModelDir,"model_bs_roformer_ep_317_sdr_12.9755");
                return File.Exists(prefix+".ckpt") && File.Exists(prefix+".yaml");
            }
        }
        public static void Configure(ProcessStartInfo info){
            info.EnvironmentVariables["RIFFDESK_MODELS"]=ModelDir;
            var extra=Get("RIFFDESK_VOCAL_MODELS");
            if(!String.IsNullOrWhiteSpace(extra))info.EnvironmentVariables["RIFFDESK_VOCAL_MODELS"]=extra;
            info.EnvironmentVariables["PYTHONUNBUFFERED"]="1";
            info.EnvironmentVariables["PYTHONNOUSERSITE"]="1";
        }
    }
}
