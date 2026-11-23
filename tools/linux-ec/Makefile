# Build against the running kernel:  make            (needs build-essential and linux-headers-$(uname -r))
obj-m := hp_ec_ffa.o
KDIR ?= /lib/modules/$(shell uname -r)/build

# Kernels 6.10-6.12 pass the service UUID to sync_send_receive2(); newer ones (e.g. 7.0) take it from the device.
FFA_H := $(KDIR)/include/linux/arm_ffa.h
SSR2_UUID := $(shell grep -A2 'sync_send_receive2' $(FFA_H) 2>/dev/null | grep -c 'const uuid_t')
ccflags-y += $(if $(filter-out 0,$(SSR2_UUID)),-DHP_EC_SSR2_UUID=1)

all:
	$(MAKE) -C $(KDIR) M=$(CURDIR) modules

clean:
	$(MAKE) -C $(KDIR) M=$(CURDIR) clean
