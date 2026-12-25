# Recovery guide

How to get the shop running again after something goes wrong. The same steps are on the **Backup and Restore**
page (*If something goes wrong*) and inside every backup file (`HOW-TO-RESTORE.txt`).

## What a backup holds

One backup file (`ApexSolePOS-backup-YYYYMMDD-HHmmss.apexbak`, Pakistan time in the name) holds the **whole
business**: all data in the database (products and their photos, the shop logo, sales, returns, payments, stock,
accounts, customers, suppliers, staff and pay, the business settings, receipt, label and report setup, users and the
audit log), the program's `appsettings.json`, a description (`manifest.json`: version, database version, figures and a
SHA-256 checksum of every file inside) and `HOW-TO-RESTORE.txt`. Next to it, `<name>.sha256` holds the checksum of the
whole file, so a copy can be checked with any SHA-256 tool.

A password-protected backup is encrypted with AES-256-GCM (key from the backup password with PBKDF2-SHA256, 300 000
rounds). **Without the backup password it cannot be restored**, also not by support. Write the password down and keep
it apart from the backups.

Not in a backup: the printers, scanner and cash drawer chosen on this computer (they belong to the computer) and the
log files.

## Before anything goes wrong

- Make a backup every evening (or set **Automatic backups**), and add at least one **extra copy** on a USB drive,
  external SSD, another computer (`\\PC-NAME\Backups`) or a cloud folder such as OneDrive.
- Unplug the USB drive after the backup and keep it away from the shop computer.
- Check the dashboard: it says when the last backup was made and warns when one failed.
- Automatic backups run while the program is open. The optional **Windows task** (Backup and Restore page) also makes
  them while the program is closed, **only while the computer is switched on and the user is signed in to Windows**.
  No backup can run while the computer is off or asleep; a missed backup is made at the next start.

## Restoring (all situations)

1. Close the program on every other computer.
2. Sign in as the owner or an administrator (the "Restore database" permission).
3. **Backup and Restore** › *Restore from a backup* › **Choose a backup file…** (or **Restore…** next to a backup in the
   history). Type the backup password if the backup is protected.
4. **Check this backup**. The program checks every checksum, the database's own integrity, that its database version is
   not newer than the program, that the figures match the backup's description and that the accounts balance. Nothing
   is changed yet.
5. Type your own password and the word **RESTORE**, then **Restore this backup** and confirm.
6. The program saves the current data (folder `Before restore` next to the database), stops all other use of the data,
   writes the backup into the database with SQLite's backup function (the live file is never just overwritten),
   updates a backup from an earlier version, and checks the result (integrity, the same figures, debits equal credits).
   If any check fails, the saved data is put back and nothing is lost.
7. The program restarts. Sign in with the user names and passwords that were in use when the backup was made.

A restore can be undone by restoring the file in `Before restore`.

## Windows was reinstalled

1. Before reinstalling: **Back up now** onto a USB drive; note the backup password if you use one.
2. Install the program and complete the short first-time setup (any names; they are replaced by the backup).
3. Restore the backup (above). Then set up the automatic backups, extra copies, backup password, printers and other
   devices again.

## The hard drive failed

1. Replace the drive and install Windows, or use another computer.
2. Install the program and complete the first-time setup.
3. Take the newest backup from the USB drive, external SSD, network folder or cloud folder and restore it.
4. Sales made after that backup are not in it: enter them again from the paper receipts.

## Moving to a new computer

1. On the old computer: finish open sales and close the shift, then **Back up now** onto a USB drive.
2. On the new computer: install, complete the first-time setup, restore the backup.
3. Set up the devices again. Stop selling on the old computer.

## The data is damaged

1. Do not delete anything. Copy the data folder (`C:\ProgramData\Apex\SolePOS`, or the one shown in Settings) to a USB drive
   for support.
2. Restore the newest backup; if it reports damage too, try the one before it, or a copy from another place.
3. If the program does not start at all, reinstall it into the same place (the data folder is kept) and restore.
4. A restore that was cut off (power cut) is noticed at the next start: the program checks the data and names the
   copy saved before the restore.

## Something was deleted or changed by mistake

Posted sales, payments, stock movements and journal entries can never be deleted; mistakes are corrected with a
return or a reversing entry. Restoring a backup returns **all** data to the time of that backup and work done since
then is lost, so contact support when unsure.

## A program update went wrong

A backup is made before every update started from the program: folder **Before update** next to the database. The program
also copies the database just before it changes its structure: folder **UpgradeBackups**. The setup program itself makes and
checks a copy there (`before-setup-…`) before it replaces any file.

- **Setup was cancelled or failed.** Start the program. It says that the update was not completed and goes on with the old
  version and the same data. Setup's log is `Updates\setup.log` in the data folder.
- **"The shop's data could not be updated for this version. It was put back exactly as it was before."** Nothing is lost.
  Contact support. To go on working meanwhile, install the previous version again with its setup file.
- **Going back to the older version after working with the new one.** The older version refuses the newer data ("already used
  with a newer version"). Ask support: the backup from **Before update** must be put back, and everything entered since the
  update must be entered again.

## PostgreSQL (network mode)

Backups of a PostgreSQL server are made with PostgreSQL's own `pg_dump` (custom format, compressed; the password is
passed in `PGPASSWORD`, never on the command line) and packed the same way (`database/apexsolepos.pgdump`). The
program does not restore a server database: the server administrator restores it with `pg_restore` into an empty
database while every client is closed, for example
`pg_restore --clean --if-exists --no-owner --dbname=apexsolepos apexsolepos.pgdump` after unpacking the backup.

On the shop server: stop the service first (`Stop-Service ApexSolePOSServer`), restore as the `apex_api` login (it
owns the database), start the service again and check `https://<server>:5443/health`. Counters show "Shop server not
reachable" meanwhile and post nothing; a bill being completed stays on the counter's screen. Counters cannot restore
a server backup (the Restore button is not offered in network mode). Automatic backups run on the server itself, in
`<DataRoot>\Backups` (`C:\ProgramData\Apex\SolePOS Server\Backups` by default).

Support: WhatsApp 0371 2218055 (Apex Integrated Services (Pvt.) Ltd.).
