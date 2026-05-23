# Git Repository

The current workspace is not a Git repository. Initialize one before linking to the remote.

## Initialization Steps
```bash
# Create .git directory
git init

# Add all current files
git add .

# Commit initial state
git commit -m "Initial commit – sprint 0 infrastructure"

# Add remote
git remote add origin https://github.com/bbedis/NetJournal.git
```

After these steps, you can push changes to the remote with:
```bash
git push -u origin main
```
