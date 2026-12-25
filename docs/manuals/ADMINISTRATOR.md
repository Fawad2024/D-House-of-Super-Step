# Administrator Manual

For the person who installs and looks after the program. Version {version}. Support: **Apex Integrated Services (Pvt.) Ltd.**, WhatsApp **0371 2218055** (+92 371 2218055).

## 1. Requirements

| | Minimum | Recommended |
|---|---|---|
| Windows | 64-bit Windows 10 version 1809 | Windows 11 |
| Processor | Intel Core i3 or equivalent | Intel Core i5 or equivalent |
| Memory | 4 GB | 8 GB or more |
| Disk | 2 GB free, more for data and backups | SSD |
| Screen | 1366 × 768 | larger |

The program contains everything it needs, including Microsoft .NET. Nothing else has to be installed on a standalone PC. Setup stops on an unsuitable Windows version, and asks before it continues with less than 4 GB of memory.

## 2. Checking the setup file

The release contains `SHA256SUMS.txt`. In PowerShell, in the folder with the setup file:

```powershell
Get-FileHash .\{setup} -Algorithm SHA256
```

The value must be the one in `SHA256SUMS.txt`. `ReleaseNotes.txt` says whether this release has a digital signature. Without one, Windows shows *Unknown publisher* and may show *Windows protected your PC*; compare the checksum before you choose **Run anyway**.

## 3. Installing

Setup needs a Windows administrator. The pages are:

1. **Welcome** and **License Agreement**.
2. **Type of installation**:
   - **Standalone PC**: one computer runs the shop and keeps its data. The normal choice.
   - **Counter of a shop server**: this computer works with the data on the shop's server. The first start opens the server connection window.
   - **Shop server**: also copies the server program (section 8). PostgreSQL is needed.
3. **Folder**, normally `C:\Program Files\Apex\SolePOS`. An upgrade does not ask for it again.
4. **Desktop shortcut**, then a summary. The summary shows the data folder and whether existing data was found.

After copying the files, setup starts the program once without a window. This checks that the program can run, that the Windows user can save in the data folder, and that existing data fits this version.

### Unattended installation

```powershell
.\{setup} /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS=desktopicon /ROLE=Standalone /LOG=C:\Temp\apex-setup.log
```

`/ROLE` is `Standalone`, `Client` or `Server`. Exit code 0 means that setup finished; look in the log for the line *Installation check ended with code 0*.

## 4. Where everything is

| What | Folder |
|---|---|
| Program | `C:\Program Files\Apex\SolePOS` |
| Shop data (database) | `C:\ProgramData\Apex\SolePOS\Data` |
| Copies made before an upgrade | `C:\ProgramData\Apex\SolePOS\Data\UpgradeBackups` |
| Backups, unless you chose another folder | `C:\ProgramData\Apex\SolePOS\Backups` |
| Logs | `C:\ProgramData\Apex\SolePOS\Logs` |
| Server program and its data (shop server only) | `C:\Program Files\Apex\SolePOS Server`, `C:\ProgramData\Apex\SolePOS Server` |

If a computer already has data in the folder of an earlier test version (`C:\ProgramData\ApexSolePOS`), the program goes on using it there. Nothing is moved. The data folder in use is shown in **Settings**.

To keep the data on another **local** disk, close the program, set `"DataRoot"` in `appsettings.json` in the program folder (write each `\` twice), and copy the content of the old data folder there. Never put the data of a standalone PC on a network drive.

## 5. Windows accounts and permissions

- Only administrators can change the program folder.
- Every Windows user of the computer can change files in the data folder. The program needs this, so that staff can work without administrator rights.
- This also means that a person at the computer can copy or delete the data files from Windows Explorer. Give staff a **standard** Windows account, lock the screen when nobody is there, and keep backups away from the computer.
- What people may do **in the program** is set on **Users and Permissions**. Give every person their own user.

## 6. After the installation

1. Complete the first-time setup (Quick Start Guide) and store the **recovery key** safely. Without it a forgotten owner password cannot be reset, also not by support.
2. Set up **automatic backups** and at least one **extra copy** on another disk.
3. Try the printers, the scanner and the cash drawer in **Settings**.
4. Make a backup and check it on the **Backup and Restore** page with **Check this backup**.

## 7. Upgrades and uninstalling

### Upgrade

Close the program and run the new setup file, or use **Help and Support**, **Updates** with a signed update file. Data, logo, settings and history are kept.

1. Setup refuses to put an older version over a newer one.
2. It copies the database to `UpgradeBackups` (`before-setup-…`), compares the copy with the original and checks it. If the copy cannot be made, or the data was already used with a newer version, setup stops before it replaces any file.
3. It replaces the program files. Your `appsettings.json` is kept.
4. At the next start, the program makes its own copy (`before-upgrade-…`) and upgrades the data. If a step fails, it puts the copy back and says so.

Old copies are not removed automatically. Delete them when the new version has worked well for some weeks.

### Uninstall

Use *Installed apps* in Windows. The program, its shortcuts and its Windows backup task are removed. **The shop's data, backups and logs are not deleted**, and installing again continues with them. Keep the records for as long as the law requires.

On a shop server the service, its firewall rule and its program are removed. The PostgreSQL database, the server's data folder, its certificate and its two settings files stay. `appsettings.Production.json` contains the database password.

## 8. Shop server for several counters (optional)

Counters talk to the server program over an encrypted connection (port 5443). Only the server program talks to PostgreSQL. Counters never hold the database password.

1. Install **PostgreSQL** 17 (or 16) on the server computer. Keep the password of its administrator `postgres` with the owner.
2. Run setup and choose **Shop server**.
3. Create the database once. Choose your own long password:

   ```powershell
   & "C:\Program Files\PostgreSQL\17\bin\psql.exe" -U postgres -v api_password="'<a long password>'" -f "C:\Program Files\Apex\SolePOS\Server\create-database.sql"
   ```

4. Choose **Set up the shop server** in the Start menu. Type the database password from step 3 when asked. The script creates the service *Apex SolePOS Server*, its https certificate and the firewall rule for private and domain networks. Write down the **certificate fingerprint** it shows.
5. On each counter run setup and choose **Counter of a shop server**. Type the server's address, for example `shop-server:5443`, press **Test connection** and compare the fingerprint.
6. The first counter sets up the shop. Register the others on **Counters and Computers**.

**Upgrading a server:** close the program on all counters, run setup on the server, then choose **Set up the shop server** again. It makes a backup with `pg_dump` first and keeps the previous program in `SolePOS Server.previous`. Then upgrade the counters.

**Moving an existing standalone shop to the server:** ask support. The data is copied with `migrate-sqlite` and checked against the original.

## 9. Looking after the program

- **Every day:** the dashboard shows the last backup and warns about a failed one.
- **Every month:** restore a backup on a spare computer, or at least use **Check this backup**. Make sure the disk has free space.
- **Audit Logs** show who changed what.
- When you ask for support, use **Help and Support**, **Save support file…**. It leaves out passwords, names and amounts. The program never sends it by itself.

## 10. Problems

| What you see | What to do |
|---|---|
| Setup: *The program is still open* | Close it, also for other signed-in Windows users, then press **Back** and **Install** |
| Setup: *The backup … could not be made* | Free some disk space and run setup again. Nothing was changed |
| Setup: *A newer version is already installed* | Use the newest setup file |
| Setup: *cannot save files in the data folder* | Run setup again as an administrator. If it stays, check the permissions of the data folder |
| *The shop's data could not be updated for this version* | The old data was put back. Contact support |
| The program does not start | Look at the newest file in `Logs`, run setup again, then contact support. Do not delete the data folder |
| Counter: *server cannot be reached* | Check the network, and that the service *Apex SolePOS Server* runs on the server |

If the data itself is damaged or the computer was lost, follow the **Backup and Recovery Guide**.
