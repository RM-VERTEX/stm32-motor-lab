$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
if(Test-Path .tools/cargo/bin/cargo.exe){
    $env:CARGO_HOME="$pwd\.tools\cargo"
    $env:RUSTUP_HOME="$pwd\.tools\rustup"
    $bin=(Get-Item '.tools/rustup/toolchains/stable-x86_64-pc-windows-gnu/lib/rustlib/x86_64-pc-windows-gnu/bin/self-contained').FullName
    $env:Path="$bin;$env:CARGO_HOME\bin;$env:Path;D:\devcpp\Dev-Cpp\MinGW64\bin"
    $env:RUSTFLAGS='-C link-self-contained=yes'
}
& ./bridge.ps1
& ./test.ps1
if (!(Test-Path node_modules/.bin/tauri.cmd)){
    npm.cmd ci --no-audit --no-fund
    if($LASTEXITCODE){throw 'npm ci failed'}
}
npm.cmd run build
if($LASTEXITCODE){throw 'Vite build failed'}
cargo build --release --features custom-protocol --manifest-path src-tauri/Cargo.toml --locked -j 6
if($LASTEXITCODE){throw 'Tauri build failed'}
& node_modules/.bin/tauri.cmd bundle -b nsis
if($LASTEXITCODE){throw 'NSIS build failed'}
New-Item -ItemType Directory -Force release/MotorLab-2.3.6 | Out-Null
Copy-Item src-tauri/target/release/bundle/nsis/*-setup.exe release -Force
Copy-Item src-tauri/target/release/motorlab.exe release/MotorLab-2.3.6 -Force
if(Test-Path src-tauri/target/release/WebView2Loader.dll){Copy-Item src-tauri/target/release/WebView2Loader.dll release/MotorLab-2.3.6 -Force}
Compress-Archive release/MotorLab-2.3.6 release/MotorLab-2.3.6-portable.zip -Force


