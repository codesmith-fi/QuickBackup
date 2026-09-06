.PHONY: all linux win clean test package-all

# Hakemistot
DIST_DIR := ./dist
LINUX_OUT := $(DIST_DIR)/linux
WIN_OUT := $(DIST_DIR)/windows

# Yleiset publish-liput
COMMON_FLAGS := -c Release --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

all: package-all

test:
	dotnet run -- --run-tests

clean:
	rm -rf $(DIST_DIR) bin obj

linux: test
	@echo "==> Building Linux single-file binary..."
	dotnet publish -r linux-x64 $(COMMON_FLAGS) -o $(LINUX_OUT)
	@echo "Linux build ready: $(LINUX_OUT)/QuickBackup"

win: test
	@echo "==> Building Windows single-file executable..."
	dotnet publish -r win-x64 $(COMMON_FLAGS) -o $(WIN_OUT)
	@echo "Windows build ready: $(WIN_OUT)/QuickBackup.exe"

package-all: clean linux win
	@echo "==> All distribution binaries built successfully in $(DIST_DIR)/"
