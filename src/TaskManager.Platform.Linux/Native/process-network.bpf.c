// Linux CO-RE definitions for the kernel fields used below.
#include <stddef.h>
#include <stdbool.h>
#include <linux/bpf.h>
#include <bpf/bpf_helpers.h>
#include <bpf/bpf_core_read.h>
#include <bpf/bpf_tracing.h>

struct sock {
    unsigned short sk_protocol;
} __attribute__((preserve_access_index));

struct socket {
    struct sock *sk;
} __attribute__((preserve_access_index));

struct task_struct {
    struct task_struct *group_leader;
    unsigned long long start_boottime;
} __attribute__((preserve_access_index));

struct process_key {
    __u32 pid;
    __u32 reserved;
    __u64 start_ticks;
};

struct network_counter {
    __u64 sent;
    __u64 received;
};

struct {
    __uint(type, BPF_MAP_TYPE_LRU_HASH);
    __uint(max_entries, 32768);
    __type(key, struct process_key);
    __type(value, struct network_counter);
} process_counters SEC(".maps");

static __always_inline int count_bytes(struct socket *socket, int bytes, bool send)
{
    if (bytes <= 0)
        return 0;

    struct sock *sk = BPF_CORE_READ(socket, sk);
    unsigned short protocol = BPF_CORE_READ_BITFIELD_PROBED(sk, sk_protocol);
    if (protocol != 6 && protocol != 17) // TCP and UDP
        return 0;

    __u32 pid = bpf_get_current_pid_tgid() >> 32;
    struct task_struct *task = (struct task_struct *)bpf_get_current_task();
    __u64 start_ns = BPF_CORE_READ(task, group_leader, start_boottime);
    if (!pid || !start_ns)
        return 0;

    // Linux x64 exposes process start time in USER_HZ (100 ticks/second).
    struct process_key key = { .pid = pid, .start_ticks = start_ns / 10000000ULL };
    struct network_counter *counter = bpf_map_lookup_elem(&process_counters, &key);
    if (!counter) {
        struct network_counter empty = {};
        bpf_map_update_elem(&process_counters, &key, &empty, BPF_NOEXIST);
        counter = bpf_map_lookup_elem(&process_counters, &key);
    }

    if (counter) {
        if (send)
            __sync_fetch_and_add(&counter->sent, (__u64)bytes);
        else
            __sync_fetch_and_add(&counter->received, (__u64)bytes);
    }
    return 0;
}

struct msghdr;

SEC("fexit/inet_sendmsg")
int BPF_PROG(send_ipv4, struct socket *socket, struct msghdr *message, size_t size, int bytes)
{
    return count_bytes(socket, bytes, true);
}

SEC("fexit/inet6_sendmsg")
int BPF_PROG(send_ipv6, struct socket *socket, struct msghdr *message, size_t size, int bytes)
{
    return count_bytes(socket, bytes, true);
}

SEC("fexit/inet_recvmsg")
int BPF_PROG(receive_ipv4, struct socket *socket, struct msghdr *message, size_t size, int flags, int bytes)
{
    return (flags & (2 | 8192)) ? 0 : count_bytes(socket, bytes, false); // MSG_PEEK | MSG_ERRQUEUE
}

SEC("fexit/inet6_recvmsg")
int BPF_PROG(receive_ipv6, struct socket *socket, struct msghdr *message, size_t size, int flags, int bytes)
{
    return (flags & (2 | 8192)) ? 0 : count_bytes(socket, bytes, false);
}

char LICENSE[] SEC("license") = "GPL";
