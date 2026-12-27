#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
use std::{io::{Write,BufReader,BufRead},process::{Command,Stdio,Child},sync::Mutex,os::windows::process::CommandExt};
use tauri::{State,ipc::Channel};
use serde_json::Value;

struct Bridge { child: Child, path: std::path::PathBuf }
impl Drop for Bridge {
    fn drop(&mut self) {
        self.child.stdin.take();
        for _ in 0..50 {
            if let Ok(Some(_))=self.child.try_wait(){break}
            std::thread::sleep(std::time::Duration::from_millis(20));
        }
        let _=self.child.kill();
        let _=self.child.wait();
        let _=std::fs::remove_file(&self.path);
    }
}
type Link=Mutex<Option<Bridge>>;
#[tauri::command]
fn connect(channel: Channel<String>, state: State<Link>)->Result<(),String>{
    let mut slot=state.lock().map_err(|_|"通信忙")?;
    *slot=None;
    let nonce=std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
    let path=std::env::temp_dir().join(format!("MotorLab-{}-{}.exe",std::process::id(),nonce));
    let bytes=include_bytes!("../bridge.exe");
    std::fs::OpenOptions::new().create_new(true).write(true).open(&path)
        .and_then(|mut f| f.write_all(bytes)).map_err(|e|e.to_string())?;
    let mut child=Command::new(&path).creation_flags(0x08000000)
        .stdin(Stdio::piped()).stdout(Stdio::piped()).spawn().map_err(|e|e.to_string())?;
    let out=child.stdout.take().unwrap();
    std::thread::spawn(move||{
        for line in BufReader::new(out).lines().map_while(Result::ok){
            if channel.send(line).is_err(){return}
        }
        let _=channel.send(String::from("{\"offline\":true}"));
    });
    *slot=Some(Bridge{child,path});
    Ok(())
}
#[tauri::command]
async fn request(data:Value,state:State<'_,Link>)->Result<(),String>{
    let mut slot=state.lock().map_err(|_|"通信忙")?;
    let input=slot.as_mut().and_then(|b|b.child.stdin.as_mut()).ok_or("通信未就绪")?;
    writeln!(input,"{}",data).map_err(|e|e.to_string())
}
fn main(){
    tauri::Builder::default().manage(Link::default())
        .invoke_handler(tauri::generate_handler![connect,request])
        .run(tauri::generate_context!()).expect("MotorLab");
}
