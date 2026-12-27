# Making the release on a clean PC

From a clean Windows to the first published setup file. Do the parts in order. Commands are for **PowerShell 7** (Start menu:
*PowerShell 7*). `D:` stands for the USB stick with the keys: use its real letter.

## Part 1. Prepare the clean PC (once)

1. Use a PC with a fresh Windows 10 or 11 and all Windows updates. Copy **nothing** from the old PC to it: no programs, no keys, no
   project folder. The source comes from GitHub.
2. On the clean PC, change the passwords of GitHub and of your e-mail, switch on **two-step sign-in** at GitHub, and sign out other
   sessions (GitHub: *Settings, Sessions*). Also look at *Settings, SSH and GPG keys* and *Developer settings* and remove what you
   do not know.
3. Install, each from its own website:
   - .NET SDK 10 (x64): <https://dotnet.microsoft.com/download/dotnet/10.0>
   - Git: <https://git-scm.com/download/win>
   - PowerShell 7: <https://aka.ms/powershell>
   - Inno Setup **6.7 or later, version 6**: <https://jrsoftware.org/isdl.php>
   - Microsoft Edge is already part of Windows.
4. Open a new PowerShell 7 window and check:

   ```powershell
   dotnet --version
   ```

   It must start with `10.0`.

## Part 2. Get the source and look at it

```powershell
git clone https://github.com/Fawad2024/D-House-of-Super-Step.git C:\Work\ApexSolePOS
```

A GitHub sign-in window opens the first time. Then:

```powershell
Set-Location C:\Work\ApexSolePOS
```

```powershell
git log --stat -10
```

The changes must be ones you know. If a commit is there that nobody of you made, stop.

## Part 3. Make the new keys (once)

Put the USB stick in. The keys must never be inside the project folder.

```powershell
dotnet run --project tools/Apex.SolePOS.LicenseGenerator -- new-key --key-id apex-2026-2 --out D:\ApexKeys
```

```powershell
dotnet run --project tools/Apex.SolePOS.LicenseGenerator -- new-key --key-id apex-updates-2026-2 --out D:\ApexKeys
```

Put the two **public** keys into the program, in place of the old ones:

```powershell
pwsh -ExecutionPolicy Bypass -File build\Set-PublicKeys.ps1 -LicenseKey D:\ApexKeys\apex-2026-2.public.pem -UpdateKey D:\ApexKeys\apex-updates-2026-2.public.pem
```

Copy `D:\ApexKeys` to a second USB stick and keep it in another safe place. The files ending in `.private.pem` are like the keys of a
safe: who has them can make licences and updates in your name, and nobody can replace them when they are lost. Never send them by
WhatsApp or e-mail and never put them on GitHub or on a shop PC.

## Part 4. Test and save the change

```powershell
dotnet test --solution ApexSolePOS.sln
```

It takes some minutes. The last lines must say `failed: 0` (two tests are skipped: they need PostgreSQL). Then:

```powershell
git config user.name "Fawwad Hassan"
```

```powershell
git config user.email "your e-mail address"
```

```powershell
git commit -am "Use the new licence and update keys"
```

```powershell
git push
```

## Part 5. Build the setup file

```powershell
pwsh -ExecutionPolicy Bypass -File build\publish.ps1
```

The folder `release` then holds `Apex-SolePOS-Setup.exe`, the PDF manuals and `SHA256SUMS.txt`. The file has no digital signature
(that needs a bought certificate), so Windows may warn at the first start.

## Part 6. Try it on a test PC

1. Copy the setup file to another PC, install it and go through first-time setup with an invented shop.
2. Make one sale, print or preview the receipt, make a backup.
3. Make a licence for it: in the program *Help and Support, About and licence, Copy activation request*. On the clean PC:

   ```powershell
   dotnet run --project tools/Apex.SolePOS.LicenseGenerator -- issue --key D:\ApexKeys\apex-2026-2.private.pem --request APEXREQ1-... --type Perpetual --scope SinglePc --out D:\Licences\test-shop.apexlic
   ```

   Make the folder `D:\Licences` first. Install the file in the program: the page must say **Licensed**.

## Part 7. Publish version 1.0.0

1. Open <https://github.com/Fawad2024/Apex-SolePOS-Updates> and choose **Releases**, **Create a new release**.
2. Tag: `v1.0.0`. Title: `Apex SolePOS 1.0.0`.
3. Drag `Apex-SolePOS-Setup.exe` and `SHA256SUMS.txt` into the box for files and wait until they are uploaded.
4. Press **Publish release**. Shops download the setup file there and install it once by hand.

Only setup files belong in this public repository: no source code, keys, licences or shop data.

## Part 8. Every later version

Version 1.0.1 is already prepared (version number and `docs\whats-new\1.0.1.txt`): get the source, test, then build and sign.
The example is for the version after it, 1.0.2. Get the newest source:

```powershell
git pull
```

Raise the version:

```powershell
(Get-Content Directory.Build.props) -replace '1\.0\.1', '1.0.2' | Set-Content Directory.Build.props
```

Write what is new in `docs\whats-new\1.0.2.txt`, one change per line, in plain words. Test as in part 4, then build and sign:

```powershell
pwsh -ExecutionPolicy Bypass -File build\publish.ps1 -UpdateKey D:\ApexKeys\apex-updates-2026-2.private.pem -ReleaseNotes docs\whats-new\1.0.2.txt
```

For the D House of Super Steps edition add `-Brand d-house-of-super-steps`. Its setup file is `D-House-of-Super-Steps-POS-Setup.exe` and
its public repository `D-House-of-Super-Steps-Updates`. Each build empties `release`, so copy the finished files away before you build
the other edition.

1. Try it on the test PC first: copy the setup file and `Apex-SolePOS-Setup.apexupdate` there into one folder, then
   *Help and Support, Updates, Install from a file*.
2. In the public repository make the release `v1.0.2` with `Apex-SolePOS-Setup.exe`.
3. **After that** upload `release\latest.apexupdate` to the repository's main page (**Add file, Upload files**), replacing the old one.
   Shops download the version within about a day and see **Update now**.
4. Save the new version number: `git add docs/whats-new`, `git commit -am "Version 1.0.2"`, then `git push`.

## If something goes wrong

| Message | What to do |
|---|---|
| *Inno Setup 6 was not found* | Install version 6, or give its folder: `-InnoSetup "C:\...\Inno Setup 6"` |
| *is inside the repository* | Choose a key folder outside the project, best on the USB stick |
| *A key named ... already exists* | The key was made before: use it, do not make another |
| *The program does not contain the public key* | Part 3 was not done in this copy, or not committed: do not publish this file |
