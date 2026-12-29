<script setup>
import { ref } from 'vue'

const count = ref(0)
</script>

<template>
  <button type="button" class="counter" @click="count++">Count is {{ count }}</button>
</template>
